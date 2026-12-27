using LazyCat.Core;
using LazyCat.Core.Event;
using LazyCat.Net;
using RedPanda.LLM;
using RedPanda.Reqs;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace RedPanda
{
    internal partial class AgentSystem
    {
        readonly ConcurrentDictionary<string, (LonnJobType t, string tool_call_id)> tool_calls = [];

        public void AddLongJob(string job_id, LonnJobType t, string tool_call_id) => tool_calls[job_id] = (t, tool_call_id);

        readonly ConcurrentQueue<AIJobStatus> exai_jobs = [];

        public void OnExAIJobDone(AIJobStatus e) => exai_jobs.Enqueue(e);

        void HandleEXAIJob()
        {
            while (exai_jobs.TryDequeue(out var e))
            {
                bool hasRpc = tool_calls.TryRemove(e.id, out var t);
                bool fromChat = _jobsFromChat.Remove(e.id, out var chatSessionId);
                if (!hasRpc && !fromChat) continue;

                if (t.t == LonnJobType.T2I)
                {
                    T2I(fromChat, chatSessionId, e, t.tool_call_id);
                }
                else if (t.t == LonnJobType.I23D)
                {
                    I23D(fromChat, chatSessionId, e, t.tool_call_id);
                }
            }
        }

        void IEventHandler<CaptureModelViewResult>.Handle(CaptureModelViewResult e)
        {
            bool hasRpc = tool_calls.TryRemove(e.call_id, out var t);
            bool fromChat = _jobsFromChat.Remove(e.call_id, out var chatSessionId);
            if (!hasRpc && !fromChat) return;

            if (t.t == LonnJobType.CMV)
            {
                CMV(fromChat, chatSessionId, e, t.tool_call_id);
            }
        }

        void CMV(bool fromChat, Guid chatSessionId, CaptureModelViewResult e, string tool_call_id)
        {
            CaptureModelViewNote note = new()
            {
                tool_call_id = tool_call_id
            };

            if (fromChat)
            {
                if (_sessions.TryGetValue(chatSessionId, out var session))
                {
                    session.PendingAsyncJobs.Remove(e.call_id);
                    var toolMsg = new ChatMessage
                    {
                        IsSelf = false,
                        Role = "tool",
                        SenderName = "Engine",
                        Timestamp = DateTime.Now,
                        Text = CEM.Serialize<BaseCmd>(note),
                        ImageURL = [e.path]
                    };
                    session.Messages.Add(toolMsg);
                    Save(session);
                    PushNote(chatSessionId, toolMsg, isWorking: true);

                    if (session.PendingAsyncJobs.Count == 0 && session.PendingCommandCount == 0)
                        CallLLM(session);
                }
            }
            else
            {
                Note(note);
            }
        }

        void T2I(bool fromChat, Guid chatSessionId, AIJobStatus e, string tool_call_id)
        {
            Text2ImageResultNote note = new()
            {
                tool_call_id = tool_call_id
            };

            try
            {
                foreach (var node in e.Output)
                {
                    if (node.Value?["images"] is JsonArray images)
                    {
                        foreach (var img in images)
                        {
                            string fname = img!["filename"]!.ToString();
                            string sfolder = img["subfolder"]!.ToString();
                            string type = img["type"]!.ToString();

                            byte[] bytes = IAIExpansion.Instance.GetFile(fname, sfolder, type).Result;

                            var rp = new ResPath($"{CONS.GenDir}/RedPanda/{Guid.NewGuid()}.png");
                            rp.CreateDir();
                            var rp2 = new ResPath($"{CONS.ResDir}/RedPanda/{Guid.NewGuid()}.res");
                            rp2.CreateDir();

                            File.WriteAllBytes(rp.fp, bytes);

                            IAssetManager.Instance.Import(new ImportJob
                            {
                                path = rp.fp,
                                save_path = rp2.fp,
                                type = 0
                            });

                            note.res_paths.Add(rp2.rp);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                note.success = false;
                note.error = ex.Message;
            }


            if (fromChat)
            {
                if (_sessions.TryGetValue(chatSessionId, out var session))
                {
                    session.PendingAsyncJobs.Remove(e.id);
                    var toolMsg = new ChatMessage
                    {
                        IsSelf = false,
                        Role = "tool",
                        SenderName = "Engine",
                        Timestamp = DateTime.Now,
                        Text = CEM.Serialize<BaseCmd>(note),
                        ImageURL = EM.GetImges(note.res_paths)
                    };
                    session.Messages.Add(toolMsg);
                    Save(session);
                    PushNote(chatSessionId, toolMsg, isWorking: true);

                    if (session.PendingAsyncJobs.Count == 0 && session.PendingCommandCount == 0)
                        CallLLM(session);
                }
            }
            else
            {
                Note(note);
            }
        }

        void I23D(bool fromChat, Guid chatSessionId, AIJobStatus e,string tool_call_id)
        {
            ImageTo3DModelResultNote note = new()
            {
                tool_call_id = tool_call_id
            };

            try
            {
                foreach (var node in e.Output)
                {
                    if (node.Value?["3d"] is JsonArray models)
                    {
                        foreach (var img in models)
                        {
                            string fname = img!["filename"]!.ToString();
                            string sfolder = img["subfolder"]!.ToString();
                            string type = img["type"]!.ToString();

                            byte[] bytes = IAIExpansion.Instance.GetFile(fname, sfolder, type).Result;

                            var ext = Path.GetExtension(fname);

                            var rp = new ResPath($"{CONS.GenDir}/RedPanda/{Guid.NewGuid()}{ext}");
                            rp.CreateDir();

                            File.WriteAllBytes(rp.fp, bytes);

                            var rp2 = new ResPath($"{CONS.ResDir}/RedPanda/{Guid.NewGuid()}");

                            var di = new DirectoryInfo(rp2.fp);

                            if (di.Exists == false) di.Create();

                            IAssetManager.Instance.ImportScene(rp.fp, rp2.fp);

                            note.prefab_res_url.Add($"{rp2.rp}/prefab.res");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                note.success = false;
                note.error = ex.Message;
            }

            if (fromChat)
            {
                if (_sessions.TryGetValue(chatSessionId, out var session))
                {
                    session.PendingAsyncJobs.Remove(e.id);
                    var toolMsg = new ChatMessage
                    {
                        IsSelf = false,
                        Role = "tool",
                        SenderName = "Engine",
                        Timestamp = DateTime.Now,
                        Text = CEM.Serialize<BaseCmd>(note)
                    };
                    session.Messages.Add(toolMsg);
                    Save(session);
                    PushNote(chatSessionId, toolMsg, isWorking: true);

                    if (session.PendingAsyncJobs.Count == 0 && session.PendingCommandCount == 0)
                        CallLLM(session);
                }
            }
            else
            {
                Note(note);
            }
        }

    }
}
