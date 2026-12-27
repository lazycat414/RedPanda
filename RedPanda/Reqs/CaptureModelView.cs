using LazyCat.Core;
using LazyCat.Core.Event;
using LazyCat.Net;

namespace RedPanda.Reqs
{

    /// <summary>
    /// 截取节点6视图
    /// </summary>
    public class CaptureModelViewReq : BaseReq
    {
        /// <summary>
        /// 场景 ID，忽略时回退为当前激活场景
        /// </summary>
        public LCID scene_id;

        /// <summary>
        /// 目标节点id
        /// </summary>
        public LCID node_id;

        /// <summary>
        /// 百万像素
        /// </summary>
        public float pixel = 1;
    }


    public class CaptureModelViewRes : BaseRes, INoFeedback, IAIJobRes
    {
        public string job_id;

        public string GetJobID() => job_id;
    }


    public class CaptureModelViewNote : Note
    {
        public string tool_call_id;

        public string path;
    }

    internal class HCaptureModelViewReq : BaseReqHandler<CaptureModelViewReq, CaptureModelViewRes>
    {
        protected override CaptureModelViewRes OnHandle(CaptureModelViewReq req)
        {
            var id = Guid.NewGuid().ToString();

            AgentSystem.Instance.AddLongJob(id, LonnJobType.CMV, req.tool_call_id);

            Publish(new CaptureModelViewEvent { call_id = id, node_id = req.node_id, pixel = req.pixel, scene_id = req.scene_id });

            return new CaptureModelViewRes { job_id = id };
        }
    }
}
