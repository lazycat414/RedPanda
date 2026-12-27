using LazyCat.Core;
using System;
using System.Collections.Generic;
using System.Text;

namespace RedPanda.LLM
{
    public class ChatConfig
    {
        public const int MinAutoSteps = 1;
        public const int MaxAutoStepsLimit = 999;
        public const int DefaultMaxAutoSteps = 30;

        public const int MinContextChars = 1;
        public const int MaxContextCharsLimit = 1024;
        public const int DefaultMaxContextChars = 256;

        public const int MinContextImages = 0;
        public const int MaxContextImagesLimit = 100;
        public const int DefaultMaxContextImages = 10;

        /// <summary>
        /// 最大自动执行步数
        /// </summary>
        public int MaxAutoSteps { get; set; } = DefaultMaxAutoSteps;

        /// <summary>
        /// 是否开启思考模式
        /// </summary>
        public bool EnableThinkingMode { get; set; } = false;

        /// <summary>
        /// 是否隐藏 tool 角色消息
        /// </summary>
        public bool HideToolMessages { get; set; } = false;

        /// <summary>
        /// 上下文最大字符总长度
        /// </summary>
        public int MaxContextChars { get; set; } = DefaultMaxContextChars;

        /// <summary>
        /// 上下文保留的最大图片数量
        /// </summary>
        public int MaxContextImages { get; set; } = DefaultMaxContextImages;

        /// <summary>
        /// 是否允许写入 .cs 代码文件
        /// </summary>
        public bool AllowWriteCS { get; set; } = false;

        /// <summary>
        /// 写代码时是否允许包含文件 IO 操作（File / Directory / FileStream 等）
        /// </summary>
        public bool AllowFileIO { get; set; } = false;

        /// <summary>
        /// 写代码时是否允许包含其他高危操作（Process / unsafe / DllImport / Net / 反射等）
        /// </summary>
        public bool AllowHighRiskOperations { get; set; } = false;

        /// <summary>
        /// 是否开启 Http MCP 服务
        /// </summary>
        public bool MCP { get; set; } = false;

        /// <summary>
        /// 校验并修正配置边界值
        /// </summary>
        public void Normalize()
        {
            MaxAutoSteps = Math.Clamp(MaxAutoSteps, MinAutoSteps, MaxAutoStepsLimit);
            MaxContextChars = Math.Clamp(MaxContextChars, MinContextChars, MaxContextCharsLimit);
            MaxContextImages = Math.Clamp(MaxContextImages, MinContextImages, MaxContextImagesLimit);
        }

        public ChatConfig Clone()
        {
            return CEM.DeSerialize<ChatConfig>(CEM.Serialize(this));
        }
    }
}
