using LazyCat.Core;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RedPanda
{
    internal class ComfyUIClient : IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly string _serverAddress;
        private readonly string _clientId;

        private ClientWebSocket? _webSocket;
        private CancellationTokenSource? _wsCts;

        /// <summary>
        /// 采样进度回调：(当前步数, 总步数)
        /// </summary>
        public Action<int, int> OnProgress;

        /// <summary>
        /// 当前正在执行的节点回调：node_id (为 null 时表示所有节点执行完毕)
        /// </summary>
        public Action<string? /*nodeId*/, string /*promptId*/> OnExecutingNode;

        /// <summary>
        /// 初始化 ComfyUI 客户端
        /// </summary>
        /// <param name="serverAddress">ComfyUI 地址（如 127.0.0.1:8188）</param>
        /// <param name="httpClient">可复用的 HttpClient 实例</param>
        public ComfyUIClient(string serverAddress = "127.0.0.1:8188", HttpClient? httpClient = null)
        {
            _serverAddress = serverAddress.TrimEnd('/');
            _clientId = Guid.NewGuid().ToString(); // 每次客户端实例化时生成唯一 ID
            _httpClient = httpClient ?? new HttpClient();
            _httpClient.BaseAddress = new Uri($"http://{_serverAddress}");
        }

        #region WebSocket 建立与接收

        /// <summary>
        /// 连接 WebSocket 并开始监听实时事件
        /// </summary>
        public async Task ConnectWebSocketAsync(CancellationToken cancellationToken = default)
        {
            _webSocket = new ClientWebSocket();
            var wsUri = new Uri($"ws://{_serverAddress}/ws?clientId={_clientId}");
            await _webSocket.ConnectAsync(wsUri, cancellationToken);

            _wsCts = new CancellationTokenSource();
            _ = ReceiveWebSocketLoopAsync(_wsCts.Token);
        }

        private async Task ReceiveWebSocketLoopAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[8192];
            using var ms = new MemoryStream();

            try
            {
                while (_webSocket != null && _webSocket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
                {
                    WebSocketReceiveResult result;
                    ms.SetLength(0);

                    // 循环接收完整的消息帧
                    do
                    {
                        result = await _webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            await _webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty, cancellationToken);
                            return;
                        }
                        ms.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    ms.Seek(0, SeekOrigin.Begin);
                    if (result.MessageType == WebSocketMessageType.Text)
                    {
                        using var reader = new StreamReader(ms, Encoding.UTF8, leaveOpen: true);
                        string messageJson = await reader.ReadToEndAsync();
                        ProcessWebSocketMessage(messageJson);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Console.WriteLine($"[WebSocket 错误]: {ex.Message}");
            }
        }

        private void ProcessWebSocketMessage(string jsonText)
        {
            try
            {
                using var doc = JsonDocument.Parse(jsonText);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var typeElement)) return;

                string type = typeElement.GetString()!;

                if (type == "executing" && root.TryGetProperty("data", out var execData))
                {
                    // 解析 nodeId
                    string? nodeId = execData.GetProperty("node").ValueKind == JsonValueKind.Null
                        ? null
                        : execData.GetProperty("node").GetString();

                    //  关键：解析出这个事件属于哪个 prompt_id
                    string promptId = execData.TryGetProperty("prompt_id", out var pIdElement)
                        ? pIdElement.GetString() ?? ""
                        : "";

                    OnExecutingNode?.Invoke(nodeId, promptId);
                }
            }
            catch { }
        }

        #endregion

        #region HTTP API 接口

        /// <summary>
        /// 提交任务 (POST /prompt)
        /// </summary>
        /// <param name="workflowApiJson">工作流 API JSON 节点数据</param>
        /// <returns>返回生成的 Prompt ID</returns>
        public async Task<string> PostPromptAsync(JsonNode workflowApiJson, CancellationToken cancellationToken = default)
        {
            var payload = new JsonObject
            {
                ["prompt"] = workflowApiJson,
                ["client_id"] = _clientId
            };

            var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            var response = await _httpClient.PostAsync("/prompt", content, cancellationToken);
            response.EnsureSuccessStatusCode();

            string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(responseBody);
            return doc.RootElement.GetProperty("prompt_id").GetString()!;
        }

        /// <summary>
        /// 获取指定 Prompt 的历史记录和输出结果 (GET /history/{promptId})
        /// </summary>
        public async Task<JsonNode?> GetHistoryAsync(string promptId, CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.GetAsync($"/history/{promptId}", cancellationToken);
            response.EnsureSuccessStatusCode();

            string jsonStr = await response.Content.ReadAsStringAsync(cancellationToken);
            var historyObj = JsonNode.Parse(jsonStr);
            return historyObj?[promptId];
        }

        /// <summary>
        /// 下载生成的图片/文件 (GET /view)
        /// </summary>
        public async Task<byte[]> GetFileAsync(string filename, string subfolder, string type, CancellationToken cancellationToken = default)
        {
            string url = $"/view?filename={Uri.EscapeDataString(filename)}&subfolder={Uri.EscapeDataString(subfolder)}&type={Uri.EscapeDataString(type)}";
            return await _httpClient.GetByteArrayAsync(url, cancellationToken);
        }

        #endregion

        #region 图片上传

        /// <summary>
        /// 上传本地文件到 ComfyUI (POST /upload/image)
        /// </summary>
        /// <param name="localFilePath">本地图片文件路径</param>
        /// <param name="overwrite">是否覆盖同名文件 (默认 true)</param>
        /// <returns>返回 ComfyUI 服务端保存的文件名（直接填入 LoadImage 节点的 image 字段）</returns>
        public async Task<string> UploadImageAsync(string localFilePath, bool overwrite = true, CancellationToken cancellationToken = default)
        {
            if (!File.Exists(localFilePath))
                throw new FileNotFoundException($"找不到要上传的图片: {localFilePath}");

            byte[] bytes = await File.ReadAllBytesAsync(localFilePath, cancellationToken);
            string filename = Path.GetFileName(localFilePath);

            return await UploadImageAsync(bytes, filename, overwrite, cancellationToken);
        }

        /// <summary>
        /// 上传图片字节数据到 ComfyUI (POST /upload/image)
        /// </summary>
        public async Task<string> UploadImageAsync(byte[] imageBytes, string filename, bool overwrite = true, CancellationToken cancellationToken = default)
        {
            using var content = new MultipartFormDataContent();

            // 1. 添加图片二进制数据
            var byteArrayContent = new ByteArrayContent(imageBytes);
            content.Add(byteArrayContent, "image", filename);

            // 2. 添加表单参数
            content.Add(new StringContent(overwrite ? "true" : "false"), "overwrite");
            content.Add(new StringContent("input"), "type");

            // 3. 发送 POST 请求
            var response = await _httpClient.PostAsync("/upload/image", content, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                string errorDetail = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new Exception($"[ComfyUI 上传图片失败 {response.StatusCode}]:\n{errorDetail}");
            }

            // 4. 解析返回的 JSON，提取保存后的文件名
            var jsonResult = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: cancellationToken);
            return jsonResult!["name"]!.ToString();
        }

        #endregion

        public void Dispose()
        {
            _wsCts?.Cancel();
            _wsCts?.Dispose();
            _webSocket?.Dispose();
            _httpClient?.Dispose();
        }
    }


    public static class REM
    {
        public static RedPandaConfig GetConfig()
        {
            var configPath = Path.Combine(EM.GetPluginDir().FullName, "Config.json");
            var serverCfg = CEM.DeSerialize<RedPandaConfig>(File.ReadAllText(configPath));
            return serverCfg;
        }


        public static void SetInputByTitle(this JsonNode workflow, string nodeTitle, string inputKey, JsonValue newValue)
        {
            foreach (var prop in workflow.AsObject())
            {
                var node = prop.Value;
                // 匹配 _meta 中的 title
                string? title = node?["_meta"]?["title"]?.ToString();

                if (title == nodeTitle && node?["inputs"] is JsonObject inputs)
                {
                    inputs[inputKey] = newValue;
                    Console.WriteLine($"[成功] 找到了界面上的节点 [{nodeTitle}] (ID: {prop.Key})，已修改 {inputKey} = {newValue}");
                    return;
                }
            }

            Console.WriteLine($"[警告] 未找到标题为 [{nodeTitle}] 的节点！");
        }
    }
}