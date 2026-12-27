using LazyCat.Core;
using LazyCat.Core.Event;
using LazyCat.Net;
using System.Text;
using System.Text.Json.Serialization;

namespace RedPanda.Reqs
{

    /// <summary>
    /// 图生3D模型
    /// </summary>
    public class ImageTo3DModelReq : BaseReq
    {
        /// <summary>
        /// 必填 2D纹理的res_url 或者 图像文件路径
        /// </summary>
        required public string url;

        /// <summary>
        /// 可选 面数(默认50000) 
        /// </summary>
        public int face_count = 50000;

        /// <summary>
        /// 可选 纹理大小(默认2048)
        /// </summary>
        public int tex_size = 2048;


        public override bool WorkonPlayMode => false;


        public override int TimeOut => 30 * 60 * 1000;
    }

    public class ImageTo3DModelResultNote : Note, IEvent, IFallibleNote
    {
        public List<string> prefab_res_url = [];

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string error;

        public bool success = true;

        public string tool_call_id;

        public string GetError() => error;
    }

    public class ImageTo3DModelRes : BaseRes, INoFeedback, IAIJobRes
    {
        public string job_id;

        public string GetJobID() => job_id;

    }

    internal class HImageTo3DModelReq : BaseReqHandler<ImageTo3DModelReq, ImageTo3DModelRes>
    {
        protected override ImageTo3DModelRes OnHandle(ImageTo3DModelReq req)
        {
            string img_base64 = "";


            if (req.url.StartsWith("res://"))
            {
                IAssetManager.Instance.TryGetSourceImage(req.url, out var fps);

                if (fps == null || fps.Length == 0)
                {
                    return Fail($"{req.url}'s source img is lost");
                }

                var fi = new FileInfo(fps[0]);

                if (fi.Exists == false)
                {
                    return Fail($"{req.url}'s source img is lost");
                }

                img_base64 = Convert.ToBase64String(File.ReadAllBytes(fi.FullName));
            }
            else
            {
                var fi = new FileInfo(req.url);

                if (fi.Exists == false)
                {
                    return Fail($"file {req.url} not exist;");
                }

                img_base64 = Convert.ToBase64String(File.ReadAllBytes(fi.FullName));
            }

            var id = IAIExpansion.Instance.Newjob("ImageTo3DModel", [("face_count", req.face_count.ToString()), ("tex_size", req.tex_size.ToString()), ("img_base64", img_base64)]);

            AgentSystem.Instance.AddLongJob(id, LonnJobType.I23D, req.tool_call_id);

            return new ImageTo3DModelRes { job_id = id };
        }
    }
}
