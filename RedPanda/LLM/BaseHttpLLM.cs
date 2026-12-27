using RedPanda.LLM;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace RedPanda.LLM
{
    internal abstract class BaseHttpLLM : ILLM, IDisposable
    {
        public const string ASSISTANT = "assistant";
        public const string USER = "user";
        public const string SYSTEM = "system";

        public const string TOOL = "tool";

        public string Model { get; set; }
        public string BaseUrl { get; set; }
        public string ApiKey { get; set; }

        public bool Thinking { get; set; } = true;

        public bool Working => _working;
        string ILLM.UserRole => USER;

        public Action<Guid, ChatMessage, bool> OnResponse { get; set; }

        protected static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly HttpClient _httpClient = new()
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        private readonly CancellationTokenSource _disposeCts = new();
        private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _sessionCts = new();

        private volatile bool _working;
        private volatile bool _disposed;

        public void Chat(Guid session_id, List<ChatMessage> messages, string systemPrompt)
        {
            if (_disposed || _working) return;

            _working = true;
            var snapshot = messages.ToList();
            _ = ExecuteChatAsync(session_id, snapshot, systemPrompt);
        }

        public void Cancel(Guid sessionId)
        {
            if (_sessionCts.TryGetValue(sessionId, out var cts))
            {
                try { cts.Cancel(); } catch { }
            }
        }

        private async Task ExecuteChatAsync(Guid sessionId, List<ChatMessage> messages, string systemPrompt)
        {
            var msgId = Guid.NewGuid();
            bool hasOutput = false;

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            _sessionCts[sessionId] = linkedCts;
            var token = linkedCts.Token;

            try
            {
                var reqBody = await BuildRequestBodyAsync(messages, systemPrompt, token);
                var json = JsonSerializer.Serialize(reqBody, reqBody.GetType(), JsonOptions);

                using var request = new HttpRequestMessage(HttpMethod.Post, GetEndpoint())
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                ConfigureRequest(request);

                using var resp = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);

                if (!resp.IsSuccessStatusCode)
                {
                    var errText = await resp.Content.ReadAsStringAsync(token);
                    throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {ParseHttpError(errText)}");
                }

                await using var stream = await resp.Content.ReadAsStreamAsync(token);
                using var reader = new StreamReader(stream, Encoding.UTF8);

                while (!token.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(token);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    if (!TryParseStreamLine(line, out var delta, out var isDone, out var error))
                        continue;

                    if (!string.IsNullOrEmpty(error))
                        throw new Exception(error);

                    if (!string.IsNullOrEmpty(delta))
                    {
                        hasOutput = true;
                        OnResponse?.Invoke(sessionId, new ChatMessage
                        {
                            ID = msgId,
                            SenderName = Model,
                            Role = ASSISTANT,
                            Text = delta,
                            Timestamp = DateTime.Now
                        }, false);
                    }

                    if (isDone) break;
                }

                if (!_disposed && !token.IsCancellationRequested)
                {
                    OnResponse?.Invoke(sessionId, new ChatMessage
                    {
                        ID = msgId,
                        SenderName = Model,
                        Role = ASSISTANT,
                        Text = string.Empty,
                        Timestamp = DateTime.Now
                    }, true);
                }
            }
            catch (OperationCanceledException) when (_disposed || token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    string err = hasOutput
                        ? $"\n\n[{ProviderTag} 错误] {ex.Message}"
                        : $"[{ProviderTag} 错误] {ex.Message}";

                    OnResponse?.Invoke(sessionId, new ChatMessage
                    {
                        ID = msgId,
                        SenderName = Model,
                        Role = ASSISTANT,
                        Text = err,
                        Timestamp = DateTime.Now
                    }, true);
                }
            }
            finally
            {
                _sessionCts.TryRemove(sessionId, out _);
                _working = false;
            }
        }

        #region 子类只需实现这几个差异点

        protected abstract string ProviderTag { get; }

        protected abstract string GetEndpoint();

        protected virtual void ConfigureRequest(HttpRequestMessage request) { }

        protected abstract Task<object> BuildRequestBodyAsync(List<ChatMessage> messages, string systemPrompt, CancellationToken token);

        /// <summary>
        /// 解析单行流式数据；返回 false 表示跳过该行（如 SSE 空行或非 data 行）
        /// </summary>
        protected abstract bool TryParseStreamLine(string line, out string delta, out bool isDone, out string error);

        protected virtual string ParseHttpError(string rawError) => rawError;

        #endregion

        #region 公共工具方法

        protected static async Task<string> ReadImageBase64Async(string path, CancellationToken token)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            byte[] bytes = await File.ReadAllBytesAsync(path, token);
            return Convert.ToBase64String(bytes);
        }

        protected static string GetImageMimeType(string path)
        {
            return Path.GetExtension(path)?.ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                ".gif" => "image/gif",
                ".bmp" => "image/bmp",
                _ => "image/png"
            };
        }

        #endregion

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _disposeCts.Cancel();
            _disposeCts.Dispose();
            OnResponse = null;
            _httpClient.Dispose();
        }
    }
}