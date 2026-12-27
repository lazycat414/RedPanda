using LazyCat.Base;
using LazyCat.Core;
using LazyCat.Core.Event;
using LazyCat.Net;
using RedPanda.LLM;
using System.Text.Json.Serialization;

namespace RedPanda.Reqs
{
    /// <summary>
    /// 文生图
    /// </summary>
    public class Text2ImageReq : BaseReq
    {
        /// <summary>
        /// 提示词
        /// </summary>
        public string prompt;

        /// <summary>
        /// 随机种子
        /// </summary>
        public long seed;

        public override bool WorkonPlayMode => false;

        public override int TimeOut => 10 * 60 * 1000;
    }


    public class Text2ImageRes : BaseRes, INoFeedback, IAIJobRes
    {
        public string job_id;

        public string GetJobID() => job_id;
    }


    public class Text2ImageResultNote : Note, IEvent, IFallibleNote
    {
        public List<string> res_paths = [];

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string error;

        public bool success = true;

        public string tool_call_id;

        public string GetError() => error;
    }


    internal class HText2ImageReq : BaseReqHandler<Text2ImageReq, Text2ImageRes>
    {
        protected override Text2ImageRes OnHandle(Text2ImageReq req)
        {
            var id = IAIExpansion.Instance.Newjob("Text2Image", [("prompt", req.prompt), ("seed", req.seed.ToString())]);

            AgentSystem.Instance.AddLongJob(id, LonnJobType.T2I,req.tool_call_id);

            return new Text2ImageRes { job_id = id };
        }
    }


}