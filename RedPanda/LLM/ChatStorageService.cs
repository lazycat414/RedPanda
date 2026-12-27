using LazyCat.Core;
using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace RedPanda.LLM
{

    public interface IChatStorageService
    {
        // 启动时调用：只读 sessions.json，按 UpdatedAt 倒序返回
        Task<List<ChatSessionSummary>> LoadSessionListAsync();

        // 切换会话时调用：按需读取 history/{sessionId}.json
        Task<(List<ChatMessage> msgs,List<LMem> mems)> LoadMessagesAsync(Guid sessionId);

        // 每次发消息 / AI回复完成时调用：保存该会话消息，并更新 sessions.json 的时间和标题
        internal Task SaveSessionAsync(AgentSession session);

        // 拖入/发送图片时调用：把本地图片拷贝进 Data/images/{sessionId}/ 并返回相对路径
        string ImportImageToSession(Guid sessionId, string sourceFilePath);

        // 删除会话时调用：清理索引、history json 和 images 子目录
        Task DeleteSessionAsync(Guid sessionId);
    }

    internal class ChatStorageService : IChatStorageService
    {
        private readonly string _baseDir;
        private readonly string _indexFilePath;
        private readonly string _historyDir;
        private readonly string _imagesDir;

        private readonly SemaphoreSlim _indexLock = new(1, 1);
        private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _sessionLocks = new();

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            IncludeFields=true,
            // 让中文直接明文保存，不转义成 \uXXXX
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public ChatStorageService(string? customBaseDir = null)
        {
            // 默认存放在: C:\Users\<用户名>\AppData\Local\RedPanda
            // 如果想直接放在 C:\Users\<用户名>\RedPanda，把下面的 LocalApplicationData 改成 UserProfile 即可
            _baseDir = customBaseDir ?? Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                "RedPanda");

            _indexFilePath = Path.Combine(_baseDir, "sessions.json");
            _historyDir = Path.Combine(_baseDir, "history");
            _imagesDir = Path.Combine(_baseDir, "images");

            Directory.CreateDirectory(_baseDir);
            Directory.CreateDirectory(_historyDir);
            Directory.CreateDirectory(_imagesDir);
        }

        public async Task<List<ChatSessionSummary>> LoadSessionListAsync()
        {
            await _indexLock.WaitAsync();
            try
            {
                var list = await ReadJsonAsync<List<ChatSessionSummary>>(_indexFilePath) ?? [];
                return list.OrderByDescending(s => s.UpdatedAt).ToList();
            }
            finally
            {
                _indexLock.Release();
            }
        }

        public async Task<(List<ChatMessage> msgs,List<LMem> mems)> LoadMessagesAsync(Guid sessionId)
        {
            var sessionLock = GetSessionLock(sessionId);
            await sessionLock.WaitAsync();
            try
            {
                var filePath = GetHistoryFilePath(sessionId);
                var data = await ReadJsonAsync<ChatSessionData>(filePath);
                if (data?.Messages == null) return ([], []);

                // 把磁盘里的相对图片路径还原成绝对路径，方便 UI 直接加载
                foreach (var msg in data.Messages)
                {
                    if (msg.ImageURL is { Count: > 0 })
                    {
                        msg.ImageURL = msg.ImageURL.Select(ToAbsolutePath).ToList();
                    }
                }

                return (data.Messages, data?.Memory ?? []);
            }
            finally
            {
                sessionLock.Release();
            }
        }

        public async Task SaveSessionAsync(AgentSession session)
        {      
            session.Summary.UpdatedAt = DateTime.Now;

            // 1. 保存会话消息内容（拷贝一份浅层对象，把图片路径转成相对路径再落盘，不污染内存中的 UI 对象）
            var serializedMessages = session.Messages.Select(m => new ChatMessage
            {
                ID = m.ID,
                IsSelf = m.IsSelf,
                SenderName = m.SenderName,
                Timestamp = m.Timestamp,
                Text = m.Text,
                Role = m.Role,
                ImageURL = m.ImageURL?.Select(ToRelativePath).ToList()
            }).ToList();

            var data = new ChatSessionData
            {
                SessionId = session.Summary.ID,
                Messages = serializedMessages,
                Memory= session.Memory.ToList()
            };

            var sessionLock = GetSessionLock(session.Summary.ID);
            await sessionLock.WaitAsync();
            try
            {
                await WriteJsonAtomicAsync(GetHistoryFilePath(session.Summary.ID), data);
            }
            finally
            {
                sessionLock.Release();
            }

            // 2. 更新 sessions.json 索引
            await _indexLock.WaitAsync();
            try
            {
                var list = await ReadJsonAsync<List<ChatSessionSummary>>(_indexFilePath) ?? [];
                var existingIndex = list.FindIndex(s => s.ID == session.Summary.ID);
                if (existingIndex >= 0)
                {
                    list[existingIndex] = session.Summary;
                }
                else
                {
                    list.Add(session.Summary);
                }

                await WriteJsonAtomicAsync(_indexFilePath, list);
            }
            finally
            {
                _indexLock.Release();
            }
        }

        public string ImportImageToSession(Guid sessionId, string sourceFilePath)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath)) return sourceFilePath;

            // 网络图片直接原样返回
            if (Uri.TryCreate(sourceFilePath, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return sourceFilePath;
            }

            if (!File.Exists(sourceFilePath)) return sourceFilePath;

            var sessionImgDir = Path.Combine(_imagesDir, sessionId.ToString());
            Directory.CreateDirectory(sessionImgDir);

            // 如果已经在当前会话的托管目录里了，不重复拷贝
            var fullSource = Path.GetFullPath(sourceFilePath);
            var fullTargetDir = Path.GetFullPath(sessionImgDir) + Path.DirectorySeparatorChar;
            if (fullSource.StartsWith(fullTargetDir, StringComparison.OrdinalIgnoreCase))
            {
                return fullSource;
            }

            var ext = Path.GetExtension(sourceFilePath);
            var destPath = Path.Combine(sessionImgDir, $"{Guid.NewGuid():N}{ext}");
            File.Copy(sourceFilePath, destPath, overwrite: true);

            return destPath;
        }

        public async Task DeleteSessionAsync(Guid sessionId)
        {
            // 1. 从索引移除
            await _indexLock.WaitAsync();
            try
            {
                var list = await ReadJsonAsync<List<ChatSessionSummary>>(_indexFilePath) ?? [];
                if (list.RemoveAll(s => s.ID == sessionId) > 0)
                {
                    await WriteJsonAtomicAsync(_indexFilePath, list);
                }
            }
            finally
            {
                _indexLock.Release();
            }

            // 2. 删除聊天记录 JSON
            var sessionLock = GetSessionLock(sessionId);
            await sessionLock.WaitAsync();
            try
            {
                var historyFile = GetHistoryFilePath(sessionId);
                if (File.Exists(historyFile))
                {
                    File.Delete(historyFile);
                }
            }
            finally
            {
                sessionLock.Release();
                _sessionLocks.TryRemove(sessionId, out _);
            }

            // 3. 删除该会话对应的图片子目录
            var sessionImgDir = Path.Combine(_imagesDir, sessionId.ToString());
            if (Directory.Exists(sessionImgDir))
            {
                try
                {
                    Directory.Delete(sessionImgDir, recursive: true);
                }
                catch
                {
                    // 若个别文件偶发被占用，忽略即可，不影响主流程
                }
            }
        }

        #region 内部辅助方法

        private SemaphoreSlim GetSessionLock(Guid sessionId)
            => _sessionLocks.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));

        private string GetHistoryFilePath(Guid sessionId)
            => Path.Combine(_historyDir, $"{sessionId}.json");

        private string ToRelativePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;

            // 只转换位于 _baseDir 内部的图片路径，网络 URL 或外部路径保持原样
            if (Path.IsPathRooted(path))
            {
                var fullPath = Path.GetFullPath(path);
                var fullBase = Path.GetFullPath(_baseDir) + Path.DirectorySeparatorChar;
                if (fullPath.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetRelativePath(_baseDir, fullPath);
                }
            }
            return path;
        }

        private string ToAbsolutePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;

            if (Uri.TryCreate(path, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return path;
            }

            return Path.IsPathRooted(path)
                ? path
                : Path.GetFullPath(Path.Combine(_baseDir, path));
        }

        private static async Task<T?> ReadJsonAsync<T>(string filePath)
        {
            if (!File.Exists(filePath)) return default;

            await using var fs = new FileStream(
                filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);

            if (fs.Length == 0) return default;
            return await JsonSerializer.DeserializeAsync<T>(fs, JsonOptions);
        }

        private static async Task WriteJsonAtomicAsync<T>(string filePath, T data)
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var tmpPath = filePath + ".tmp";

            // 必须确保 FileStream 先关闭释放，再执行 File.Move
            await using (var fs = new FileStream(
                tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(fs, data, JsonOptions);
            }

            File.Move(tmpPath, filePath, overwrite: true);
        }

        #endregion
    }

    public interface IChatConfigService
    {
        /// <summary>
        /// 获取当前内存中的配置快照（线程安全，返回副本防止外部误改）
        /// </summary>
        ChatConfig Current { get; }

        /// <summary>
        /// 配置变更事件（保存 / 局部更新 / 重置成功后触发）
        /// </summary>
        event Action<ChatConfig>? ConfigChanged;

        /// <summary>
        /// 启动时调用：从 config.json 加载配置；若不存在或损坏则初始化默认配置并落盘
        /// </summary>
        Task<ChatConfig> LoadAsync();

        /// <summary>
        /// 全量保存配置到 config.json
        /// </summary>
        Task SaveAsync(ChatConfig config);

        /// <summary>
        /// 原子地基于最新配置修改部分字段并保存
        /// </summary>
        Task<ChatConfig> UpdateAsync(Action<ChatConfig> updater);

        /// <summary>
        /// 恢复默认配置并保存
        /// </summary>
        Task<ChatConfig> ResetAsync();


        public static readonly IChatConfigService Instance=DI.Resolve<IChatConfigService>();
    }

    public class ChatConfigService : IChatConfigService
    {
        private readonly string _baseDir;
        private readonly string _configFilePath;

        private readonly SemaphoreSlim _fileLock = new(1, 1);
        private readonly object _stateLock = new();

        private ChatConfig _current = new();
        private bool _isLoaded;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public event Action<ChatConfig>? ConfigChanged;

        public ChatConfig Current
        {
            get
            {
                lock (_stateLock)
                {
                    return _current.Clone();
                }
            }
        }

        public ChatConfigService()
        {
            // 与 ChatStorageService 保持一致：默认存放在 C:\Users\<用户名>\AppData\Local\RedPanda\config.json
            _baseDir =  Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                "RedPanda");

            _configFilePath = Path.Combine(_baseDir, "config.json");
            Directory.CreateDirectory(_baseDir);
        }

        public async Task<ChatConfig> LoadAsync()
        {
            await _fileLock.WaitAsync();
            try
            {
                var config = await LoadOrCreateInternalAsync();
                UpdateCache(config);
                return config.Clone();
            }
            finally
            {
                _fileLock.Release();
            }
        }

        public async Task SaveAsync(ChatConfig config)
        {
            ArgumentNullException.ThrowIfNull(config);

            var toSave = config.Clone();
            toSave.Normalize();

            await _fileLock.WaitAsync();
            try
            {
                await WriteJsonAtomicAsync(_configFilePath, toSave);
                UpdateCache(toSave);
            }
            finally
            {
                _fileLock.Release();
            }

            ConfigChanged?.Invoke(toSave.Clone());
        }

        public async Task<ChatConfig> UpdateAsync(Action<ChatConfig> updater)
        {
            ArgumentNullException.ThrowIfNull(updater);

            ChatConfig updated;
            await _fileLock.WaitAsync();
            try
            {
                var baseConfig = _isLoaded
                    ? Current
                    : await LoadOrCreateInternalAsync();

                updater(baseConfig);
                baseConfig.Normalize();

                await WriteJsonAtomicAsync(_configFilePath, baseConfig);
                UpdateCache(baseConfig);
                updated = baseConfig.Clone();
            }
            finally
            {
                _fileLock.Release();
            }

            ConfigChanged?.Invoke(updated.Clone());
            return updated;
        }

        public async Task<ChatConfig> ResetAsync()
        {
            var defaults = new ChatConfig();
            defaults.Normalize();

            await _fileLock.WaitAsync();
            try
            {
                await WriteJsonAtomicAsync(_configFilePath, defaults);
                UpdateCache(defaults);
            }
            finally
            {
                _fileLock.Release();
            }

            ConfigChanged?.Invoke(defaults.Clone());
            return defaults.Clone();
        }

        #region 内部辅助方法

        private async Task<ChatConfig> LoadOrCreateInternalAsync()
        {
            ChatConfig? loaded = null;
            bool needWriteBack = false;

            if (File.Exists(_configFilePath))
            {
                try
                {
                    loaded = await ReadJsonAsync<ChatConfig>(_configFilePath);
                }
                catch (JsonException)
                {
                    // 配置文件损坏时回退为默认配置
                    loaded = null;
                }
            }

            if (loaded == null)
            {
                loaded = new ChatConfig();
                needWriteBack = true;
            }

            int beforeSteps = loaded.MaxAutoSteps;
            loaded.Normalize();
            if (beforeSteps != loaded.MaxAutoSteps)
            {
                needWriteBack = true;
            }

            if (needWriteBack)
            {
                await WriteJsonAtomicAsync(_configFilePath, loaded);
            }

            return loaded;
        }

        private void UpdateCache(ChatConfig config)
        {
            lock (_stateLock)
            {
                _current = config.Clone();
                _isLoaded = true;
            }
        }

        private static async Task<T?> ReadJsonAsync<T>(string filePath)
        {
            if (!File.Exists(filePath)) return default;

            await using var fs = new FileStream(
                filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);

            if (fs.Length == 0) return default;
            return await JsonSerializer.DeserializeAsync<T>(fs, JsonOptions);
        }

        private static async Task WriteJsonAtomicAsync<T>(string filePath, T data)
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var tmpPath = filePath + ".tmp";

            await using (var fs = new FileStream(
                tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(fs, data, JsonOptions);
            }

            File.Move(tmpPath, filePath, overwrite: true);
        }

        #endregion
    }


}