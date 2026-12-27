using LazyCat.Base;
using LazyCat.Core;
using LazyCat.Core.Event;
using LazyCat.Net;
using RedPanda.LLM;

namespace RedPanda.Reqs
{
    #region Chat 内部协议（均标记 [HideInEditor]，不暴露给 AI）

    [HideInEditor]
    public class ChatReq : BaseReq
    {
        public Guid session_id;
        public string title;
        public string msg;

        public string provider;

        public string model;

        public List<string> image_urls;

        public override bool WorkonPlayMode => false;
    }

    public class ChatNote : Note, IContainImage, IEvent
    {
        public Guid session_id;
        public ChatMessage msg;
        public bool is_working;
        public bool is_delta; // true: msg.Text 为增量片段; false: 完整消息
        public string[] res_urls;

        public string[] GetImgeURL() => res_urls;
    }


    [HideInEditor]
    public class GetChatSessionsReq : BaseReq { }

    public class GetChatSessionsRes : BaseRes
    {
        public List<ChatSessionSummary> list = [];
        public List<Guid> working_ids = [];
    }

    [HideInEditor]
    public class GetChatMessagesReq : BaseReq
    {
        public Guid session_id;
    }

    public class GetChatMessagesRes : BaseRes
    {
        public Guid session_id;
        public List<ChatMessage> list = [];
        public bool is_working;

        public string provider;

        public string model;
    }


    [HideInEditor]
    public class DeleteChatSessionReq : BaseReq
    {
        public Guid session_id;

        public override bool WorkonPlayMode => false;
    }

    [HideInEditor]
    public class CancelChatReq : BaseReq
    {
        public Guid session_id;
    }

    #endregion

    #region Chat Handlers（只做转发，逻辑全在 AgentSystem）

    internal class HChatReq : BaseReqHandler<ChatReq>
    {
        protected override BaseRes OnHandle(ChatReq req)
            => AgentSystem.Instance.Add(req);
    }

    internal class HGetChatSessionsReq : BaseReqHandler<GetChatSessionsReq, GetChatSessionsRes>
    {
        protected override GetChatSessionsRes OnHandle(GetChatSessionsReq req)
            => AgentSystem.Instance.GetSessions();
    }

    internal class HGetChatMessagesReq : BaseReqHandler<GetChatMessagesReq, GetChatMessagesRes>
    {
        protected override GetChatMessagesRes OnHandle(GetChatMessagesReq req)
            => AgentSystem.Instance.GetMessages(req);
    }

    internal class HDeleteChatSessionReq : BaseReqHandler<DeleteChatSessionReq>
    {
        protected override BaseRes OnHandle(DeleteChatSessionReq req)
            => AgentSystem.Instance.DeleteSession(req);
    }

    internal class HCancelChatReq : BaseReqHandler<CancelChatReq>
    {
        protected override BaseRes OnHandle(CancelChatReq req)
            => AgentSystem.Instance.Cancel(req);
    }

    #endregion
}
