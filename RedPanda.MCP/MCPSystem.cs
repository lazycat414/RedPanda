using LazyCat.Base;
using LazyCat.Core;
using LazyCat.Core.Event;
using LazyCat.Core.GlobalSystem;
using LazyCat.Net;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RedPanda.LLM;
using RedPanda.Reqs;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace RedPanda.MCP
{
    [ManagedSystem(work = RunningMode.Editor)]
    internal class MCPSystem : BasicSystem, IEventHandler<CaptureModelViewResult>, IDisposable
    {
        public static MCPSystem Instance { get; private set; } = new MCPSystem();



        private sealed class PendingMcpJob
        {
            public LonnJobType JobType;
            public string CallId = string.Empty;
            public TaskCompletionSource<(BaseCmd note, List<string>? imgs)> Tcs = null!;
        }

        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private McpServerOptions? _serverOptions;
        private bool _started;

        // 后台 HTTP 线程 -> 主线程调度队列
        private readonly ConcurrentQueue<Action> _mainThreadQueue = new();

        // 外部 AI 生图 / 3D 完成队列（由外部调用 OnExAIJobDone 入队）
        private readonly ConcurrentQueue<AIJobStatus> _exaiJobs = new();

        // 当前 MCP 正在挂起等待的异步长任务 (job_id -> PendingMcpJob)
        private readonly ConcurrentDictionary<string, PendingMcpJob> _pendingJobs = new();

        public void OnExAIJobDone(AIJobStatus e)
        {
            if (!_started) return;

            _exaiJobs.Enqueue(e);
        }

        public override void Update()
        {
            var config = IChatConfigService.Instance.Current;

            if (config.MCP == false)
            {
                if (_started)
                {
                    StopSever();
                }
            }
            else
            {
                if (!_started)
                {
                    IAIExpansion.Instance.OnJobDone += OnExAIJobDone;
                    _started = true;
                    StartServer();
                }

                // 每帧最多消费 1 条，避免高频请求时挤占 WPF 共用的 Req 通信通道
                if (_mainThreadQueue.TryDequeue(out var action))
                {
                    try
                    {
                        action();
                    }
                    catch (Exception ex)
                    {
                        ILogger.GlobalLogger.Error(ex, 554887);
                    }
                }

                HandleEXAIJob();
            }


        }

        private void HandleEXAIJob()
        {
            while (_exaiJobs.TryDequeue(out var e))
            {
                if (!_pendingJobs.TryRemove(e.id, out var pending))
                    continue;

                if (pending.JobType == LonnJobType.T2I)
                {
                    var (note, imgs) = AgentReqHelper.ProcessT2IOutput(e, pending.CallId);
                    pending.Tcs.TrySetResult((note, imgs));
                }
                else if (pending.JobType == LonnJobType.I23D)
                {
                    var note = AgentReqHelper.ProcessI23DOutput(e, pending.CallId);
                    pending.Tcs.TrySetResult((note, null));
                }
            }
        }

        void IEventHandler<CaptureModelViewResult>.Handle(CaptureModelViewResult e)
        {
            if (!_pendingJobs.TryRemove(e.call_id, out var pending))
                return;

            if (pending.JobType == LonnJobType.CMV)
            {
                var note = new CaptureModelViewNote
                {
                    tool_call_id = pending.CallId
                };
                pending.Tcs.TrySetResult((note, string.IsNullOrEmpty(e.path) ? null : [e.path]));
            }
        }

        #region MCP Tools: help & call

        private async Task<CallToolResult> Help(
            [Description("可选：批量查询这些请求的详细参数说明，如 [\"AddComponentReq\", \"MoveNodeReq\"]")]
            string[]? names = null,
            [Description("可选：按关键词过滤命令列表")]
            string? keyword = null,
            CancellationToken ct = default)
        {
            var text = await RunOnMainThreadAsync(() =>
            {
                if (names is { Length: > 0 })
                {
                    var sb = new StringBuilder();
                    foreach (var name in names)
                    {
                        if (!IReqParser.Instance.TryGetReqType(name, out var type) || IsBlockedReqType(type))
                        {
                            sb.AppendLine($"未知或未开放的请求: {name}");
                            continue;
                        }

                        // 复用系统现有的 HelpReq(name) 输出（仅包含带 XML 注释的字段）
                        var detailRes = Request(new HelpReq { name = type!.Name });
                        var detailText = ExtractHelpText(detailRes);
                        if (!string.IsNullOrWhiteSpace(detailText))
                        {
                            sb.AppendLine(detailText);
                        }
                        else
                        {
                            AppendFilteredSchemaText(sb, type);
                        }

                        // 补充过滤掉基类与隐藏/JsonIgnore后的 [required] 字段提示
                        var reqFields = GetRequiredFieldNames(type);
                        if (reqFields.Count > 0)
                        {
                            sb.AppendLine($"[{type.Name} 必填字段]: {string.Join(", ", reqFields)}");
                        }
                    }
                    return sb.ToString().TrimEnd();
                }

                // 无参时复用 HelpReq 获取总览文本，按行过滤内部与 HideInEditor 命令
                var helpRes = Request(new HelpReq());
                var rawHelp = ExtractHelpText(helpRes);
                if (string.IsNullOrWhiteSpace(rawHelp))
                {
                    rawHelp = string.Join("\n", IReqParser.Instance.GetReqTypes().Values
                        .Where(t => !IsBlockedReqType(t))
                        .Select(t => t.Name)
                        .Distinct()
                        .OrderBy(n => n));
                }

                var lines = rawHelp.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
                    .Where(line =>
                    {
                        var cmdName = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                        if (string.IsNullOrEmpty(cmdName)) return true;
                        if (IReqParser.Instance.TryGetReqType(cmdName, out var t) && IsBlockedReqType(t)) return false;
                        return true;
                    });

                if (!string.IsNullOrWhiteSpace(keyword))
                {
                    lines = lines.Where(line => line.Contains(keyword, StringComparison.OrdinalIgnoreCase));
                }

                return string.Join("\n", lines);
            }, ct);

            return new CallToolResult
            {
                Content = [new TextContentBlock { Text = text }]
            };
        }

        private async Task<CallToolResult> Call(
            [Description("请求名称，例如 AddComponentReq、GetOpenedSceneReq、ScreenshootReq")]
            string req_name,
            [Description("请求参数 JSON 对象")]
            JsonElement? args = null,
            IProgress<ProgressNotificationValue>? progress = null,
            CancellationToken ct = default)
        {
            string? trackedJobId = null;

            try
            {
                var jsonElement = args is { ValueKind: JsonValueKind.Object } el
                    ? el
                    : JsonDocument.Parse("{}").RootElement;

                var callId = Guid.NewGuid().ToString("N");

                int time_out = 1000;

                // 查类型 + 黑名单/HideInEditor校验 + 必填校验 + 反序列化 + Request + 同步打包，全部在主线程完成
                var dispatch = await RunOnMainThreadAsync(() =>
                {
                    if (!IReqParser.Instance.TryGetReqType(req_name, out var reqType) || IsBlockedReqType(reqType))
                    {
                        return (error: $"未知或未开放的请求: {req_name}，请先调用 help 查询可用命令。",
                                jobId: (string?)null,
                                reqTypeName: req_name,
                                syncText: (string?)null,
                                syncError: false,
                                syncImages: (List<string>?)null);
                    }

                    // 1. 预校验 required 字段
                    var missing = FindMissingRequiredFields(reqType!, jsonElement);
                    if (missing.Count > 0)
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine($"参数校验失败: {reqType!.Name} 缺少必填字段: {string.Join(", ", missing)}");
                        var detailRes = Request(new HelpReq { name = reqType.Name });
                        var detailText = ExtractHelpText(detailRes);
                        if (!string.IsNullOrWhiteSpace(detailText))
                            sb.AppendLine(detailText);
                        else
                            AppendFilteredSchemaText(sb, reqType);

                        return (sb.ToString().TrimEnd(), null, reqType.Name, null, true, null);
                    }

                    // 2. 反序列化为具体 BaseReq
                    var bq = (BaseReq)CEM.DeSerialize(jsonElement.GetRawText(), reqType!)!;

                    time_out = bq.TimeOut;

                    // 3. 主线程执行 Request
                    var r = Request(bq);
                    string? jid = (r.success && r is IAIJobRes job) ? job.GetJobID() : null;

                    if (!string.IsNullOrEmpty(jid) && TryMapLongJobType(reqType!.Name, out var jobType))
                    {
                        _pendingJobs[jid] = new PendingMcpJob
                        {
                            JobType = jobType,
                            CallId = callId,
                            Tcs = new TaskCompletionSource<(BaseCmd, List<string>?)>(
                                TaskCreationOptions.RunContinuationsAsynchronously)
                        };
                        return (null, jid, reqType.Name, null, false, null);
                    }

                    // 同步请求：主线程直接完成序列化与图片路径提取
                    var text = AgentReqHelper.SerializeCmd(r);
                    var imgs = AgentReqHelper.ExtractImagesFromRes(r);
                    return (null, null, reqType!.Name, text, GetCmdIsError(r), imgs);
                }, ct);

                if (dispatch.error != null)
                    return ErrorResult(dispatch.error);

                // 4. 同步请求直接返回
                if (string.IsNullOrEmpty(dispatch.jobId))
                    return BuildToolResult(dispatch.syncText!, dispatch.syncError, dispatch.syncImages);

                // 5. 异步长任务 (T2I / I23D / CMV)：挂起等待并每 5 秒发 progress 保活（兜底超时 10 分钟）
                trackedJobId = dispatch.jobId;
                var pending = _pendingJobs[trackedJobId];

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(TimeSpan.FromMilliseconds(time_out));
                using var cancelReg = waitCts.Token.Register(() =>
                {
                    if (_pendingJobs.TryRemove(trackedJobId, out var removed))
                        removed.Tcs.TrySetCanceled(waitCts.Token);
                });

                int elapsed = 0;
                while (!pending.Tcs.Task.IsCompleted)
                {
                    await Task.WhenAny(pending.Tcs.Task, Task.Delay(5000, waitCts.Token)).ConfigureAwait(false);
                    if (!pending.Tcs.Task.IsCompleted)
                    {
                        elapsed += 5;
                        progress?.Report(new ProgressNotificationValue
                        {
                            Progress = elapsed,
                            Message = $"{dispatch.reqTypeName} 后台处理中 ({elapsed}s)..."
                        });
                    }
                }

                var (note, imgs) = await pending.Tcs.Task.ConfigureAwait(false);
                var (noteText, noteError) = await RunOnMainThreadAsync(
                    () => (AgentReqHelper.SerializeCmd(note), GetCmdIsError(note)), ct);

                return BuildToolResult(noteText, noteError, imgs);
            }
            catch (OperationCanceledException)
            {
                return ErrorResult($"请求 {req_name} 已取消或超时");
            }
            catch (Exception ex)
            {
                return ErrorResult($"执行 {req_name} 异常: {ex.Message}");
            }
            finally
            {
                if (!string.IsNullOrEmpty(trackedJobId))
                    _pendingJobs.TryRemove(trackedJobId, out _);
            }
        }

        private static bool IsBlockedReqType(Type? type) =>
            type == null ||
            type.HaveAttribute<HideInEditorAttribute>();

        private static bool TryMapLongJobType(string reqName, out LonnJobType jobType)
        {
            if (reqName.Equals("Text2ImageReq", StringComparison.OrdinalIgnoreCase))
            {
                jobType = LonnJobType.T2I;
                return true;
            }
            if (reqName.Equals("ImageTo3DModelReq", StringComparison.OrdinalIgnoreCase))
            {
                jobType = LonnJobType.I23D;
                return true;
            }
            if (reqName.Equals("CaptureModelViewReq", StringComparison.OrdinalIgnoreCase))
            {
                jobType = LonnJobType.CMV;
                return true;
            }
            jobType = default;
            return false;
        }

        private static string? ExtractHelpText(BaseRes helpRes)
        {
            if (!helpRes.success) return null;

            var t = helpRes.GetType();
            var val = t.GetField("help")?.GetValue(helpRes) as string
                   ?? t.GetProperty("help")?.GetValue(helpRes) as string;

            return string.IsNullOrWhiteSpace(val) ? AgentReqHelper.SerializeCmd(helpRes) : val;
        }

        private static bool IsVisibleBusinessMember(MemberInfo m)
        {
            if (m.DeclaringType == typeof(BaseReq) || m.DeclaringType == typeof(BaseCmd))
                return false;


            if (m.GetCustomAttributes(inherit: true).Any(a => a.GetType().Name == "JsonIgnoreAttribute"))
                return false;

            return true;
        }

        private static List<string> GetRequiredFieldNames(Type reqType)
        {
            var list = new List<string>();
            foreach (var f in reqType.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (IsVisibleBusinessMember(f) && f.GetCustomAttribute<RequiredMemberAttribute>() != null)
                    list.Add(f.Name);
            }
            foreach (var p in reqType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (IsVisibleBusinessMember(p) && p.GetCustomAttribute<RequiredMemberAttribute>() != null)
                    list.Add(p.Name);
            }
            return list;
        }

        private static List<string> FindMissingRequiredFields(Type reqType, JsonElement obj)
        {
            var missing = new List<string>();
            foreach (var name in GetRequiredFieldNames(reqType))
            {
                if (!HasJsonPropertyIgnoreCase(obj, name))
                    missing.Add(name);
            }
            return missing;
        }

        private static bool HasJsonPropertyIgnoreCase(JsonElement obj, string name)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind != JsonValueKind.Null)
                {
                    return true;
                }
            }
            return false;
        }

        private static void AppendFilteredSchemaText(StringBuilder sb, Type reqType)
        {
            sb.AppendLine($"### {reqType.Name}");
            foreach (var f in reqType.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (IsVisibleBusinessMember(f))
                    AppendMemberLine(sb, f.Name, f.FieldType, f);
            }
            foreach (var p in reqType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (IsVisibleBusinessMember(p))
                    AppendMemberLine(sb, p.Name, p.PropertyType, p);
            }
        }

        private static void AppendMemberLine(StringBuilder sb, string name, Type memberType, MemberInfo info)
        {
            bool isReq = info.GetCustomAttribute<RequiredMemberAttribute>() != null;
            var actualType = Nullable.GetUnderlyingType(memberType) ?? memberType;

            string typeDesc = actualType.Name;
            if (actualType.IsEnum)
            {
                var enumItems = Enum.GetValues(actualType).Cast<object>()
                    .Select(v => $"{Convert.ToInt64(v)}={v}");
                typeDesc = $"Enum({string.Join(", ", enumItems)})";
            }

            var desc = info.GetCustomAttribute<DescriptionAttribute>()?.Description;
            sb.Append($"- {name} ({typeDesc})");
            if (isReq) sb.Append(" [required]");
            if (!string.IsNullOrEmpty(desc)) sb.Append($" : {desc}");
            sb.AppendLine();
        }

        private static bool GetCmdIsError(BaseCmd cmd)
        {
            if (cmd is BaseRes br) return !br.success;
            if (cmd is IFallibleNote note) return !string.IsNullOrEmpty(note.GetError());
            if (cmd is CaptureModelViewNote) return false;
            return true;
        }

        private static CallToolResult BuildToolResult(string text, bool isError, List<string>? imagePaths)
        {
            var contents = new List<ContentBlock>
            {
                new TextContentBlock { Text = text }
            };

            if (imagePaths != null)
            {
                foreach (var path in imagePaths)
                {
                    if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                    var bytes = File.ReadAllBytes(path);
                    var mime = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                               path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                        ? "image/jpeg"
                        : "image/png";
                    contents.Add(ImageContentBlock.FromBytes(bytes, mime));
                }
            }

            return new CallToolResult
            {
                IsError = isError,
                Content = contents
            };
        }

        private static CallToolResult ErrorResult(string msg) => new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = msg }]
        };

        #endregion

        #region HttpListener + StreamableHttpServerTransport

        private void StartServer()
        {
            try
            {
                _serverOptions = new McpServerOptions
                {
                    ServerInfo = new Implementation { Name = "LazyCat-mcp", Version = "1.0.0" },
                    ToolCollection =
                   [
                       new ExposeErrorTool(McpServerTool.Create(Help, new McpServerToolCreateOptions
                        {
                            Name = "help",
                            Description = "查询编辑器可用的命令及参数定义。不传参数返回全部命令列表；传入 names 可批量查询具体请求的必填/可选字段。"
                        })),
                        new ExposeErrorTool(McpServerTool.Create(Call, new McpServerToolCreateOptions
                        {
                            Name = "call",
                            Description = "执行编辑器命令（支持同步指令及文生图/图生3D/6视图等异步任务）。"
                        }))
                   ]
                };

                var Prefix = string.Format("http://127.0.0.1:{0}/",REM.GetConfig().mcp);

                _cts = new CancellationTokenSource();
                _listener = new HttpListener();
                _listener.Prefixes.Add(Prefix);
                _listener.Start();

                _ = AcceptLoopAsync(_cts.Token);

                ILogger.GlobalLogger.Debug($"[MCP] Listening at {Prefix}mcp");
            }
            catch (Exception ex)
            {
                ILogger.GlobalLogger.Debug($"[MCP] Start Failed: {ex}");
            }
        }

        private void StopSever()
        {
            IAIExpansion.Instance.OnJobDone -= OnExAIJobDone;
            _cts?.Cancel();
            _listener?.Close();
            _started = false;
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener is { IsListening: true })
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch (HttpListenerException) when (ct.IsCancellationRequested) { break; }
                catch (ObjectDisposedException) { break; }
                catch { continue; }

                _ = HandleHttpRequestAsync(ctx, ct);
            }
        }

        private sealed class ExposeErrorTool(McpServerTool innerTool) : DelegatingMcpServerTool(innerTool)
        {
            public override async ValueTask<CallToolResult> InvokeAsync(
                RequestContext<CallToolRequestParams> request,
                CancellationToken cancellationToken = default)
            {
                try
                {
                    return await base.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not McpException)
                {
                    var detail = ex.InnerException is { } inner
                        ? $"{ex.GetType().Name}: {ex.Message} -> {inner.GetType().Name}: {inner.Message}"
                        : $"{ex.GetType().Name}: {ex.Message}";
                    throw new McpException(detail, ex);
                }
            }
        }

        private async Task HandleHttpRequestAsync(HttpListenerContext ctx, CancellationToken ct)
        {
            var req = ctx.Request;
            var res = ctx.Response;

            try
            {
                res.AddHeader("Access-Control-Allow-Origin", "*");
                res.AddHeader("Access-Control-Allow-Methods", "GET, POST, DELETE, OPTIONS");
                res.AddHeader("Access-Control-Allow-Headers", "Content-Type, Accept, Mcp-Session-Id, Mcp-Protocol-Version, Last-Event-ID");

                var path = req.Url?.AbsolutePath.TrimEnd('/') ?? "";
                if (!string.Equals(path, "/mcp", StringComparison.OrdinalIgnoreCase)) { res.StatusCode = 404; return; }
                if (req.HttpMethod == "OPTIONS") { res.StatusCode = 204; return; }
                if (req.HttpMethod != "POST") { res.StatusCode = 405; return; }

                string body;
                using (var reader = new StreamReader(req.InputStream, Encoding.UTF8))
                    body = await reader.ReadToEndAsync().ConfigureAwait(false);

                var message = JsonSerializer.Deserialize<JsonRpcMessage>(body, McpJsonUtilities.DefaultOptions);
                if (message == null) { res.StatusCode = 400; return; }

                if (message is JsonRpcRequest)
                {
                    res.StatusCode = 200;
                    res.ContentType = "text/event-stream";
                    res.SendChunked = true;
                }
                else
                {
                    res.StatusCode = 202;
                }

                await using var transport = new StreamableHttpServerTransport { Stateless = true };
                await using var server = McpServer.Create(transport, _serverOptions!);

                var runTask = server.RunAsync(ct);
                await transport.HandlePostRequestAsync(message, res.OutputStream, ct).ConfigureAwait(false);
                await transport.DisposeAsync().ConfigureAwait(false);

                try { await runTask.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            catch (Exception ex)
            {
                ILogger.GlobalLogger.Error(ex, 88774);
                try { res.StatusCode = 500; } catch { }
            }
            finally
            {
                try { res.OutputStream.Close(); } catch { }
                try { res.Close(); } catch { }
            }
        }

        private Task<T> RunOnMainThreadAsync<T>(Func<T> func, CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reg = ct.Register(() => tcs.TrySetCanceled(ct));

            _mainThreadQueue.Enqueue(() =>
            {
                reg.Dispose();
                if (ct.IsCancellationRequested) { tcs.TrySetCanceled(ct); return; }
                try { tcs.TrySetResult(func()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });

            return tcs.Task;
        }

        public override void Dispose()
        {
            if (_started)
                IAIExpansion.Instance.OnJobDone -= OnExAIJobDone;

            _cts?.Cancel();
            try { _listener?.Stop(); } catch { }
            try { _listener?.Close(); } catch { }
            _cts?.Dispose();
        }

        #endregion
    }
}