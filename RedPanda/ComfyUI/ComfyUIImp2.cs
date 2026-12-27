using LazyCat.Core;
using RedPanda.Reqs;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace RedPanda.ComfyUI
{
    public class ComfyImp : IAIExpansion
    {
        public ComfyImp()
        {
            LoadInternalWorkflows();
        }

        public string Newjob(string job_code, IEnumerable<(string k,string v)> kvs)
        {
            if (!_wfs.TryGetValue(job_code, out var wf))
            {
                throw new KeyNotFoundException($"未找到工作流: {job_code}");
            }

            var workflow = JsonNode.Parse(wf)
                ?? throw new InvalidOperationException($"工作流 JSON 解析失败: {job_code}");

            Dictionary<string,string> dict = [];

            foreach(var (k, v) in kvs)
            {
                dict[k] = v;
            }

            // 利用标题反射将弱类型 Dictionary 注入到工作流的 inputs 节点
            workflow.SetInputByTitle("dict", "value", JsonValue.Create(CEM.Serialize(dict))!);

            var client = GetClient();
            var promptId = client.PostPromptAsync(workflow).Result;

            // 初始化任务排队状态 (struct 赋值)
            _jobStatuses[promptId] = new AIJobStatus
            {
                id=promptId,
                State = AIJobState.Queued,
                Progress = 0f,
                Output = null,
                Error = string.Empty
            };



            return promptId;
        }

        private ComfyUIClient? _client;
        private readonly object _clientLock = new();
        private readonly ConcurrentDictionary<string, AIJobStatus> _jobStatuses = new();
        private readonly Dictionary<string, string> _wfs = [];

        public event Action<AIJobStatus> OnJobDone;


        void LoadInternalWorkflows()
        {
            var dir = new DirectoryInfo(CEM.ToFilePath(Path.Combine(EM.GetPluginDir().FullName, "Workflows")));
            if (dir.Exists)
            {
                foreach (var f in dir.GetFiles())
                {
                    if (f.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        _wfs[Path.GetFileNameWithoutExtension(f.Name)] = File.ReadAllText(f.FullName);
                    }
                }
            }
        }

        // 单例模式，避免重复触发 WebSocket 连接
        ComfyUIClient GetClient()
        {
            if (_client != null) return _client;

            lock (_clientLock)
            {
                if (_client != null) return _client;

                var serverCfg = REM.GetConfig();

                var client = new ComfyUIClient(serverCfg.comfyui);

                // 订阅节点执行与完成状态通知
                client.OnExecutingNode = HandleJobProgressOrFinishedAsync;

                _ = client.ConnectWebSocketAsync();

                _client = client;
                return _client;
            }
        }

        private async void HandleJobProgressOrFinishedAsync(string? nodeId, string promptId)
        {
            if (string.IsNullOrEmpty(promptId)) return;

            // 1. nodeId 不为空时，代表节点正在运行
            if (nodeId != null)
            {
                // 注意：因为是 struct，必须覆盖更新
                _jobStatuses.AddOrUpdate(promptId,
                    new AIJobStatus { State = AIJobState.Working },
                    (k, old) => { old.State = AIJobState.Working; return old; });

                return;
            }

            if (_jobStatuses.TryRemove(promptId, out var state) == false) return;

            try
            {
                var client = GetClient();
                var history = await client.GetHistoryAsync(promptId);

                JsonObject? outputs = null;
                if (history != null)
                {
                    if (history[promptId]?["outputs"] is JsonObject promptOutputs)
                        outputs = promptOutputs;
                    else if (history["outputs"] is JsonObject directOutputs)
                        outputs = directOutputs;
                }

                state.State = AIJobState.Done;
                state.Progress = 1;
                state.Output = outputs;
            }
            catch (Exception ex)
            {
                state.State = AIJobState.Failed;
                state.Error = ex.Message;
            }

            AgentSystem.Instance.OnExAIJobDone(state);

            OnJobDone?.Invoke(state);
        }

        public Task<byte[]> GetFile(string filename, string subfolder, string type, CancellationToken cancellationToken = default)
        {
            return GetClient().GetFileAsync(filename, subfolder, type, cancellationToken);
        }
    }


}
