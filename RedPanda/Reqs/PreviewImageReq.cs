using LazyCat.Core;
using LazyCat.Net;
using System;
using System.Collections.Generic;
using System.Text;

namespace RedPanda.Reqs
{
    /// <summary>
    /// 查看纹理图像
    /// </summary>
    public class PreviewImageReq : BaseReq
    {
        /// <summary>
        /// 纹理res_url 或者 图像文件路径
        /// </summary>
        public string url;
    }

    public class PreviewImageRes : BaseRes, IContainImage
    {

        public string url;

        public string[] GetImgeURL() => [url];
    }

    internal class HPreviewImageReq : BaseReqHandler<PreviewImageReq, PreviewImageRes>
    {
        protected override PreviewImageRes OnHandle(PreviewImageReq req)
        {
            if (req.url.StartsWith("res://"))
            {
                var r = ResourceManager.Instance.Load<Texture>(req.url);

                if (r == null) return Fail($"{req.url} not exist");

                return new PreviewImageRes { url = req.url };
            }
            else
            {
                var fi = new FileInfo(req.url);

                if (fi.Exists == false) return Fail($"{req.url} not exist");

                return new PreviewImageRes { url = req.url };
            }

        }
    }

}
