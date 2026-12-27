using LazyCat.Core;
using LazyCat.Core.Event;
using LazyCat.Core.GlobalSystem;
using LazyCat.Net;
using RedPanda.LLM;
using RedPanda.Reqs;
using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace RedPanda
{
    public struct LMem
    {
        public uint id;

        public string mem;
    }

    internal class AgentSession
    {
        public ChatSessionSummary Summary;
        public List<ChatMessage> Messages = [];
        public ChatMessage StreamingMessage; // 暂存流式中的消息，切会话再切回时不丢失
        public HashSet<string> PendingAsyncJobs = [];
        public int PendingCommandCount;
        public ulong CommandBatchId;
        public bool NeedNextLLM;
        public int AutoSteps;
        public bool IsWorking;
        public bool IsCancelled;
        public List<LMem> Memory = [];
    }

    [ManagedSystem(work = RunningMode.Editor)]
    internal partial class AgentSystem : BasicSystem,IEventHandler<CaptureModelViewResult>
    {
        public static AgentSystem Instance { get; private set; } = new AgentSystem();

        readonly IChatStorageService storage = new ChatStorageService();

        // 统一接收流式分片与结束信号，严格保序
        readonly ConcurrentQueue<(Guid sessionId, ChatMessage msg, bool isDone)> _llmResponses = new();

        // 待执行的 Request 队列：每个 tick 只出队并执行一条有效请求
        readonly Queue<(Guid sessionId, ulong batchId, string input)> _pendingRequests = new();

        readonly Dictionary<Guid, AgentSession> _sessions = [];
        readonly Dictionary<string, Guid> _jobsFromChat = []; // job_id -> session_id

        public AgentSystem()
        {
            LLMManager.OnResponse = (id, msg, isDone) => _llmResponses.Enqueue((id, msg, isDone));
        }

        string provider;

        string model;

        ILLM LLM => LLMManager.GetLLM(provider);

        public BaseRes Add(ChatReq req)
        {
            provider = req.provider;
            model = req.model;

            var session = GetOrLoadSession(req.session_id, req.title);
            session.IsCancelled = false;
            session.StreamingMessage = null;
            session.AutoSteps = 0;
            session.PendingAsyncJobs.Clear();
            ResetPendingCommands(session);
            session.Summary.Provider = provider;
            session.Summary.Model = model;

            // 图片交由引擎侧托管到会话目录
            var managedUrls = new List<string>();

            if (req.image_urls != null)
            {
                foreach (var url in req.image_urls)
                {
                    if (!string.IsNullOrEmpty(url))
                        managedUrls.Add(storage.ImportImageToSession(req.session_id, url));
                }
            }

            ProcessMemoryCommands(session, req.msg);

            session.Messages.Add(new ChatMessage
            {
                IsSelf = true,
                Role = LLM?.UserRole ?? "user",
                SenderName = "Me",
                Timestamp = DateTime.Now,
                Text = req.msg,
                ImageURL = managedUrls
            });

            Save(session);

            if (!EnqueueCommands(session, ParseCommands(req.msg)))
            {
                CallLLM(session);
            }

            return new BaseRes { success = true };
        }

        public GetChatSessionsRes GetSessions()
        {
            var diskList = storage.LoadSessionListAsync().Result ?? [];
            var map = diskList.ToDictionary(s => s.ID);
            foreach (var kv in _sessions)
            {
                if (kv.Value.Summary != null)
                    map[kv.Key] = kv.Value.Summary;
            }

            return new GetChatSessionsRes
            {
                success = true,
                list = [.. map.Values],
                working_ids = [.. _sessions.Where(kv => kv.Value.IsWorking).Select(kv => kv.Key)]
            };
        }

        public GetChatMessagesRes GetMessages(GetChatMessagesReq req)
        {
            var session = GetOrLoadSession(req.session_id, null);
            var list = new List<ChatMessage>(session.Messages);
            if (session.StreamingMessage != null)
            {
                list.Add(session.StreamingMessage);
            }

            return new GetChatMessagesRes
            {
                success = true,
                session_id = req.session_id,
                list = list,
                is_working = session.IsWorking,
                model = session.Summary.Model,
                provider = session.Summary.Provider
            };
        }

        public BaseRes DeleteSession(DeleteChatSessionReq req)
        {
            if (_sessions.Remove(req.session_id, out var session))
            {
                session.IsCancelled = true;
                session.IsWorking = false;
                session.StreamingMessage = null;
                session.PendingAsyncJobs.Clear();
                ResetPendingCommands(session);
            }
            LLM?.Cancel(req.session_id);
            storage.DeleteSessionAsync(req.session_id).Wait();
            return new BaseRes { success = true };
        }

        public BaseRes Cancel(CancelChatReq req)
        {
            if (_sessions.TryGetValue(req.session_id, out var session))
            {
                session.IsCancelled = true;
                session.IsWorking = false;
                session.StreamingMessage = null;
                session.PendingAsyncJobs.Clear();
                ResetPendingCommands(session);
                LLM?.Cancel(req.session_id);
                PushNote(req.session_id, null, isWorking: false);
            }
            return new BaseRes { success = true };
        }

        public override void Update()
        {
            Guid pendingSessionId = Guid.Empty;
            ChatMessage pendingTemplate = null;
            StringBuilder pendingDelta = null;

            void FlushPendingDelta()
            {
                if (pendingDelta != null && pendingDelta.Length > 0 && pendingTemplate != null)
                {
                    var merged = new ChatMessage
                    {
                        ID = pendingTemplate.ID,
                        IsSelf = false,
                        Role = pendingTemplate.Role,
                        SenderName = pendingTemplate.SenderName,
                        Timestamp = pendingTemplate.Timestamp,
                        Text = pendingDelta.ToString()
                    };
                    ProcessLLMDelta(pendingSessionId, merged, pushNote: true);
                    pendingDelta.Clear();
                }
            }

            while (_llmResponses.TryDequeue(out var item))
            {
                if (!item.isDone)
                {
                    if (pendingDelta != null &&
                        (pendingSessionId != item.sessionId || pendingTemplate?.ID != item.msg?.ID))
                    {
                        FlushPendingDelta();
                    }

                    pendingSessionId = item.sessionId;
                    pendingTemplate = item.msg;
                    pendingDelta ??= new StringBuilder();
                    if (!string.IsNullOrEmpty(item.msg?.Text))
                        pendingDelta.Append(item.msg.Text);
                }
                else
                {
                    FlushPendingDelta();

                    if (!string.IsNullOrEmpty(item.msg?.Text))
                    {
                        ProcessLLMDelta(item.sessionId, item.msg, pushNote: false);
                    }

                    FinishLLMResponse(item.sessionId, item.msg);
                }
            }

            FlushPendingDelta();
            ProcessOnePendingRequest();
            HandleEXAIJob();
        }

        static List<string> ParseCommands(string text)
        {
            var commands = new List<string>();
            foreach (var line in (text ?? string.Empty).Split(["\r\n", "\n"], StringSplitOptions.None))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith('/') && trimmed.Length > 1 && char.IsLetter(trimmed[1]))
                    commands.Add(trimmed);
            }

            return commands;
        }

        void ProcessLLMDelta(Guid sessionId, ChatMessage deltaMsg, bool pushNote)
        {
            if (deltaMsg == null || string.IsNullOrEmpty(deltaMsg.Text))
                return;

            if (!_sessions.TryGetValue(sessionId, out var session) || session.IsCancelled)
                return;

            session.IsWorking = true;

            if (session.StreamingMessage == null || session.StreamingMessage.ID != deltaMsg.ID)
            {
                session.StreamingMessage = new ChatMessage
                {
                    ID = deltaMsg.ID,
                    IsSelf = false,
                    Role = deltaMsg.Role ?? "assistant",
                    SenderName = deltaMsg.SenderName,
                    Timestamp = deltaMsg.Timestamp == default ? DateTime.Now : deltaMsg.Timestamp,
                    Text = deltaMsg.Text
                };
            }
            else
            {
                session.StreamingMessage.Text += deltaMsg.Text;
            }

            if (pushNote)
            {
                Note(new ChatNote
                {
                    session_id = sessionId,
                    msg = deltaMsg,
                    is_delta = true,
                    is_working = true
                });
            }
        }

        void FinishLLMResponse(Guid sessionId, ChatMessage endMsg)
        {
            if (!_sessions.TryGetValue(sessionId, out var session) || session.IsCancelled)
                return;

            var msg = session.StreamingMessage;
            if (msg == null || (endMsg != null && msg.ID != endMsg.ID))
            {
                msg = new ChatMessage
                {
                    ID = endMsg?.ID ?? Guid.NewGuid(),
                    IsSelf = false,
                    Role = endMsg?.Role ?? "assistant",
                    SenderName = endMsg?.SenderName,
                    Timestamp = endMsg?.Timestamp ?? DateTime.Now,
                    Text = endMsg?.Text ?? string.Empty
                };
            }
            else if (string.IsNullOrEmpty(msg.Text) && !string.IsNullOrEmpty(endMsg?.Text))
            {
                // 兜底：如果流式没攒到文本而结束包带了全量文本，补上去
                msg.Text = endMsg.Text;
            }

            // 关键：一定要用最终确定下来的 msg.Text，而不是 endMsg.Text！
            string text = msg.Text ?? string.Empty;

            ProcessMemoryCommands(session, text);

            session.StreamingMessage = null;
            session.Messages.Add(msg);
            Save(session);

            var commands = ParseCommands(text);
            bool hasCmd = commands.Count > 0;

            // 1. 把完整 AI 消息推给 UI（ID 与流式相同，UI 会对齐文本而不重复建气泡）
            PushNote(sessionId, msg, isWorking: hasCmd);

            // 2. 将命令入队，后续在 Update() 中每个 tick 执行一条
            if (hasCmd)
            {
                EnqueueCommands(session, commands);
            }
        }

        private const int MaxMemChars = 256;
        private const int MaxMemCount = 40; // 可选：防止记忆无限膨胀，按需调整

        static void ProcessMemoryCommands(AgentSession session, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            bool inThinkBlock = false;
            bool inCodeBlock = false;

            using var reader = new StringReader(text);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                    continue;

                // 1. 跳过 <think>...</think>（你开了 EnableThinking，避免模型自言自语时误触发）
                if (trimmed.StartsWith("<think>", StringComparison.OrdinalIgnoreCase))
                {
                    if (!trimmed.Contains("</think>", StringComparison.OrdinalIgnoreCase))
                        inThinkBlock = true;
                    continue;
                }
                if (inThinkBlock)
                {
                    if (trimmed.Contains("</think>", StringComparison.OrdinalIgnoreCase))
                        inThinkBlock = false;
                    continue;
                }

                // 2. 跳过 Markdown 代码块（避免模型举例说明时误触发）
                if (trimmed.StartsWith("```"))
                {
                    inCodeBlock = !inCodeBlock;
                    continue;
                }
                if (inCodeBlock)
                    continue;

                // 3. 添加记忆: $mem xxxxxx
                if (IsCommandPrefix(trimmed, "$mem"))
                {
                    string content = trimmed[4..].Trim();
                    if (content.Length == 0)
                        continue;

                    // 限制最长 256 字符（并防止截断 Emoji 等 UTF-16 代理对）
                    if (content.Length > MaxMemChars)
                    {
                        int cut = MaxMemChars;
                        if (char.IsHighSurrogate(content[cut - 1]))
                            cut--;
                        content = content[..cut];
                    }

                    // 去重：内容完全相同就不重复存
                    bool exists = false;
                    for (int i = 0; i < session.Memory.Count; i++)
                    {
                        if (string.Equals(session.Memory[i].mem, content, StringComparison.Ordinal))
                        {
                            exists = true;
                            break;
                        }
                    }
                    if (exists)
                        continue;

                    // 超过条数上限时淘汰最早的一条（如果不需要自动淘汰可删掉这 2 行）
                    if (session.Memory.Count >= MaxMemCount)
                        session.Memory.RemoveAt(0);

                    session.Memory.Add(new LMem
                    {
                        id = session.Summary.MemID++,
                        mem = content
                    });
                }
                // 4. 删除记忆: $rmem 3 / $rmem #3 / $rmem 1 2
                else if (IsCommandPrefix(trimmed, "$rmem"))
                {
                    string arg = trimmed[5..].Trim();
                    if (arg.Length == 0)
                        continue;

                    var parts = arg.Split([' ', ',', '，', ';'], StringSplitOptions.RemoveEmptyEntries);
                    foreach (var part in parts)
                    {
                        var token = part.TrimStart('#');
                        if (uint.TryParse(token, out uint targetId))
                        {
                            session.Memory.RemoveAll(m => m.id == targetId);
                        }
                    }
                }
            }
        }

        static bool IsCommandPrefix(string line, string cmd)
        {
            return line.StartsWith(cmd, StringComparison.OrdinalIgnoreCase) &&
                   (line.Length == cmd.Length || char.IsWhiteSpace(line[cmd.Length]));
        }

        static void ResetPendingCommands(AgentSession session)
        {
            session.CommandBatchId++;
            session.PendingCommandCount = 0;
            session.NeedNextLLM = false;
        }

        bool EnqueueCommands(AgentSession session, List<string> commands)
        {
            if (commands == null || commands.Count == 0)
                return false;

            session.IsWorking = true;
            session.PendingCommandCount += commands.Count;

            foreach (var input in commands)
            {
                _pendingRequests.Enqueue((session.Summary.ID, session.CommandBatchId, input));
            }

            return true;
        }

        void ProcessOnePendingRequest()
        {
            while (_pendingRequests.TryDequeue(out var item))
            {
                if (!_sessions.TryGetValue(item.sessionId, out var session) ||
                    session.IsCancelled ||
                    session.CommandBatchId != item.batchId)
                {
                    continue;
                }

                session.PendingCommandCount = Math.Max(0, session.PendingCommandCount - 1);
                ExecuteSingleCommand(session, item.input);
                break; // 每个 tick 只执行一条 request
            }
        }

        void ExecuteSingleCommand(AgentSession session, string input)
        {
            ulong batchId = session.CommandBatchId;
            ChatMessage toolMsg = null;

            try
            {
                BaseReq bq = IReqParser.Instance.ParseReq(input);
                BaseRes res = Request(bq);

                if (session.IsCancelled || session.CommandBatchId != batchId)
                    return;

                // 异步生图任务：登记后先跳过，等 HandleJob 完成再回传给 LLM
                if (res.success && res is IAIJobRes job && !string.IsNullOrEmpty(job.GetJobID()))
                {
                    var job_id = job.GetJobID();

                    _jobsFromChat[job_id] = session.Summary.ID;
                    session.PendingAsyncJobs.Add(job_id);
                }
                else if (!(res.success && res is INoFeedback))
                {
                    List<string> ImageURL = null;

                    if (res is IContainImage ci)
                    {
                        ImageURL = EM.GetImges(ci.GetImgeURL());
                    }
                    else if (res.GetType().Name == "ScreenshootRes")
                    {
                        var type = res.GetType();
                        var fi = type.GetField("path");
                        if (fi?.GetValue(res) is string value)
                        {
                            ImageURL = [value];
                        }
                    }

                    toolMsg = new ChatMessage
                    {
                        IsSelf = false,
                        Role = "tool",
                        SenderName = "Engine",
                        Timestamp = DateTime.Now,
                        Text = SerializeRes(res),
                        ImageURL = ImageURL
                    };

                    session.NeedNextLLM = true;
                }
            }
            catch (Exception ex)
            {
                if (session.IsCancelled || session.CommandBatchId != batchId)
                    return;

                toolMsg = new ChatMessage
                {
                    IsSelf = false,
                    Role = "tool",
                    SenderName = "Engine",
                    Timestamp = DateTime.Now,
                    Text = SerializeRes(new BaseRes { error = ex.Message, success = false })
                };
                session.NeedNextLLM = true;
            }

            if (toolMsg != null)
            {
                session.Messages.Add(toolMsg);
                Save(session);
                PushNote(session.Summary.ID, toolMsg, isWorking: true);
            }

            // 排队中的命令全部跑完且没有挂起的异步任务时，再调下一轮 LLM 或结束工作态
            if (session.PendingCommandCount == 0 && session.PendingAsyncJobs.Count == 0)
            {
                if (session.NeedNextLLM)
                {
                    session.NeedNextLLM = false;
                    CallLLM(session);
                }
                else
                {
                    PushNote(session.Summary.ID, null, isWorking: false);
                }
            }
        }

        static string SerializeRes(BaseRes res)
        {
            return ReplaceLazyCatType(CEM.Serialize<BaseCmd>(res));
        }

        static readonly Regex TypeRegex = new(
            @"LazyCat\.Reqs\.([^,\s""']+),\s*LazyCat\.Reqs\b",
            RegexOptions.Compiled);

        /// <summary>
        /// 将 "LazyCat.Reqs.XXXX, LazyCat.Reqs" 替换为 "XXXX"
        /// </summary>
        public static string ReplaceLazyCatType(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            return TypeRegex.Replace(input, "$1");
        }

        void CallLLM(AgentSession session)
        {
            if (session.PendingCommandCount > 0)
            {
                session.NeedNextLLM = true;
                return;
            }

            if (LLM == null)
            {
                PushNote(session.Summary.ID, null, isWorking: false);
                return;
            }

            var config = IChatConfigService.Instance.Current;

            var max = config.MaxAutoSteps;

            if (++session.AutoSteps > max)
            {
                var stopMsg = new ChatMessage
                {
                    IsSelf = false,
                    Role = "assistant",
                    SenderName = "System",
                    Timestamp = DateTime.Now,
                    Text = $"[已达到单次最大自动执行步数 {max}，暂停执行]"
                };
                session.Messages.Add(stopMsg);
                Save(session);
                PushNote(session.Summary.ID, stopMsg, isWorking: false);
                return;
            }

            session.IsWorking = true;

            // 裁剪旧图与早期长文本后再发给 LLM，不动原 session.Messages
            var llmMsgs = BuildContext(session.Messages, 6, config.MaxContextImages, config.MaxContextChars * 1024);

            LLM.Model = model;
            LLM.Thinking = config.EnableThinkingMode;

            StringBuilder sb = new();

            var sp = EM.GetSystemPrompt(session.Memory);

            LLM.Chat(session.Summary.ID, llmMsgs, sp);
        }

        AgentSession GetOrLoadSession(Guid id, string title)
        {
            if (_sessions.TryGetValue(id, out var s))
                return s;

            var list = storage.LoadSessionListAsync().Result;
            var summary = list.FirstOrDefault(x => x.ID == id)
                ?? new ChatSessionSummary { ID = id, Title = string.IsNullOrEmpty(title) ? "新对话" : title };

            var re = storage.LoadMessagesAsync(id).Result;

            s = new AgentSession
            {
                Summary = summary,
                Messages = re.msgs,
                Memory = re.mems
            };
            _sessions[id] = s;
            return s;
        }

        void PushNote(Guid sessionId, ChatMessage msg, bool isWorking)
        {
            if (_sessions.TryGetValue(sessionId, out var session))
                session.IsWorking = isWorking;

            Note(new ChatNote
            {
                session_id = sessionId,
                msg = msg,
                is_delta = false,
                is_working = isWorking,
                res_urls = msg?.ImageURL?.ToArray()
            });
        }

        void Save(AgentSession session)
        {
            _ = storage.SaveSessionAsync(session);
        }

        // 上下文裁剪：只留最近 2 张图 + 折叠早期长 tool 返回 + 限制总字符
        static List<ChatMessage> BuildContext(List<ChatMessage> history, int keepRecent = 6, int maxImages = 10, int maxChars = 256 * 1024)
        {
            var result = new List<ChatMessage>(history.Count);
            int recentStart = Math.Max(0, history.Count - keepRecent);

            var keepImgIdx = new HashSet<int>();
            int imgBudget = maxImages;
            for (int i = history.Count - 1; i >= 0 && imgBudget > 0; i--)
            {
                if (history[i].ImageURL is { Count: > 0 })
                {
                    keepImgIdx.Add(i);
                    imgBudget -= history[i].ImageURL.Count;
                }
            }

            for (int i = 0; i < history.Count; i++)
            {
                var src = history[i];
                var copy = new ChatMessage
                {
                    ID = src.ID,
                    IsSelf = src.IsSelf,
                    Role = src.Role,
                    SenderName = src.SenderName,
                    Timestamp = src.Timestamp,
                    Text = src.Text,
                    ImageURL = keepImgIdx.Contains(i) ? [.. src.ImageURL] : null
                };

                if (src.ImageURL is { Count: > 0 } && copy.ImageURL == null)
                    copy.Text = $"{copy.Text}\n[历史图像已省略]";

                if (i < recentStart && copy.Role == "tool" && (copy.Text?.Length ?? 0) > 600)
                    copy.Text = $"[历史工具输出已折叠，原长 {copy.Text.Length} 字符，开头: {copy.Text[..150]}...]";

                result.Add(copy);
            }

            int total = result.Sum(m => m.Text?.Length ?? 0);
            int drop = result.Count > 0 && result[0].Role == "system" ? 1 : 0;

            while (total > maxChars && result.Count - drop > keepRecent)
            {
                total -= result[drop].Text?.Length ?? 0;
                result.RemoveAt(drop);

                // 防止删掉 assistant(tool_calls) 后留下孤立的 tool 消息
                while (drop < result.Count && result[drop].Role == "tool")
                {
                    total -= result[drop].Text?.Length ?? 0;
                    result.RemoveAt(drop);
                }
            }

            return result;
        }

 
    }
}