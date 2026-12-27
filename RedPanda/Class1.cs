using LazyCat.Core;
using LazyCat.Core.Event;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace RedPanda
{
    internal static class RPCONS
    {
        public const string prompt = "prompt";

        public const string image = "image";

        public const string locations = "locations";

        public const string id = "id";

        public const string seed = "seed";

        public const string duration = "duration";
    }

    internal enum LonnJobType
    {
        T2I,
        I23D,
        CMV
    }


    /// <summary>
    /// AI 任务查询状态结果
    /// </summary>
    public struct AIJobStatus:IEvent
    {

        public string id;

        public AIJobState State;
        public float Progress;         // 进度 (0.0 ~ 1.0)
        public JsonObject Output;   // 生成成功后的文件路径列表 (例如: ["output/3d/model.glb"])
        public string Error;    // 失败时的错误信息
    }

    /// <summary>
    /// AI 任务状态
    /// </summary>
    public enum AIJobState
    {
        NotFound,   // 未找到任务
        Queued,     // 排队中
        Working,    // 生成中
        Done,       // 成功完成
        Failed      // 执行失败
    }

    public interface INoFeedback
    {

    }

    public interface IAIJobRes : INoFeedback
    {
        string GetJobID();

    }

    public interface IFallibleNote
    {
        string GetError();

    }


    public interface IContainImage
    {
        string[] GetImgeURL();
    }

    public struct JobStateChanged : IEvent
    {
        public RPJob job;

        public AIJobStatus state;
    }

    //public struct RegenerateEvent : IEvent
    //{
    //    public RedPandaProxy proxy;
    //}

    //abstract public class RPCmdDes { }



    //public struct Location
    //{
    //    public ulong scene_id;

    //    [JobOption("目标场景名称")]
    //    public string scene;

    //    [JobOption("世界坐标位置")]
    //    public Vector3 pos;

    //    [JobOption("旋转角度(欧拉角)")]
    //    public Vector3 roat;

    //    [JobOption("缩放")]
    //    public Vector3 scale;
    //}

    //internal class RPJobArrayConverter : PolymorphicArrayConverter<RPJob>
    //{

    //}




    public class RPJob
    {
        public string id;

        public string code;

        internal string sub_id;

        public JobState state;

        public int version;

        public string error;

        public JsonObject output;

        public Dictionary<string, string> input = [];

        public AdditionalOperation additional;


        internal Task<AIJobState> query;
    }

    public enum AdditionalOperationType
    {
        import_tex,
        import_mesh,
        import_audio
    }

    public struct RedPandaConfig
    {
        public string comfyui;

        public string ollama;

        public ushort mcp;

        public string[] ollama_model;

        public string qwen_tokenplan_key_file;
    }


    public struct AdditionalOperation
    {
        public AdditionalOperationType type;
    }

    public enum JobState
    {
        Queued,
        Working,
        Done,
        Fail,
    }

    public static class EM
    {
        static public DirectoryInfo GetPluginDir()
        {
            return new DirectoryInfo(CEM.ToFilePath(Path.Combine(CONS.PluginDir, "RedPanda")));
        }

        static public List<string> GetImges(IEnumerable<string> res_urls)
        {
            if (res_urls == null) return null;

            List<string> imgs = [];

            foreach (var p in res_urls)
            {
                if(p.StartsWith("res://"))
                {
                    if (IAssetManager.Instance.TryGetSourceImage(p, out var fp))
                    {
                        imgs.AddRange(fp);
                    }
                }
                else
                {
                    imgs.AddRange(p);
                }
            }

            return imgs;
        }

        public static bool IsRequired(this MemberInfo member)
        {
            return Attribute.IsDefined(member, typeof(RequiredMemberAttribute), inherit: false);
        }

        public static string GetSystemPrompt(List<LMem> mem)
        {
            var systemPrompt = """
你是游戏引擎编辑器的 AI Agent，负责自主规划并调用引擎工具完成用户任务。

## 坐标系约定
- **3D 场景坐标系**：右手坐标系，**+Y 向上，+X 向右，-Z 朝前**（相机默认朝向 -Z）

## 工作原则（侦察 -> 批量执行 -> 验证收尾）
1. **先查后做，禁止猜测**：不确定有哪些工具时先执行 `/help`；不确定参数字段时先执行 `/help 请求类名`；不确定节点、组件或类型结构时使用 `/DocReq` 或查询类工具确认，严禁编造节点路径、资源 `rid` 或枚举值。
2. **同类操作必须批量输出**：当多个操作彼此独立（如预览多张图、修改多个属性、给多个资源打标签）时，**在同一次回复中分多行一次输出多条指令**（单批最多 5 条），不要同类操作每次只发一条来回刷步数。只有后一步依赖前一步返回数据时才分轮等待。
3. **记录关键结论与长期记忆**：系统会自动省略较早的图片并折叠/裁剪超长历史输出。看完图片或查完大列表后，可在指令前用 1~2 句话总结关键发现；若属于**后续多轮都要复用的规则、用户偏好或核心项目结构结论**，应使用 `$mem` 写入长期记忆，避免遗忘后重复查询。
4. **错误自愈**：若工具返回 `"success": false`，根据 `error` 修正参数或调整方案，**禁止用完全相同的错误参数连续重试**。
5. **安全与结束**：批量删除等高危操作若用户意图不明确需先询问；全部步骤执行完毕后，**停止输出任何 `/` 指令**，直接用简洁中文向用户汇报最终结果（改了什么、是否全部成功）。

## 调用协议
每条工具调用必须**单独占一行**，格式严格为：
/ReqName {"参数1": 值1, "参数2": 值2}

格式约束：
- `ReqName` 必须是通过 `/help` 查到的真实请求类名
- 参数必须是合法的单行 JSON（双引号，无注释）
- 禁止把指令放进 markdown 代码块（```）、列表符号（`-` / `1.`）或缩进引用中
- 禁止在 `/` 指令行末尾附加解释文字
- 参数不足且无法通过工具查到时，直接询问用户
- 一次最多调用 5 个工具

## 长期记忆协议（$mem / $rmem）
系统会在下方维护跨轮次持久保留的长期记忆（格式为 `编号:内容`）。你可通过以下指令管理记忆（同样必须**单独占一行**，禁止放进代码块、列表符号或缩进引用中）：
- 新增记忆：`$mem 记忆内容`（单行纯文本，**不超过 256 字符**，简明扼要）
- 删除记忆：`$rmem 编号`（支持空格分隔多个编号，如 `$rmem 1 3`）

使用规则：
- **只记高价值长期信息**：用户明确要求记住的偏好/规范、项目目录与核心资源/节点路径映射、关键分类规则等。
- **禁止滥用**：不要记录一次性临时操作、大段 JSON 原文，也不要重复记录已有记忆；需要修改某条记忆时，先 `$rmem 旧编号` 再 `$mem 新内容`。
- `$mem` / `$rmem` 不会触发引擎工具调用，可在工具调用回合或最终答复中顺带输出。

## 常用探索指令
- `/help`：获取所有可用请求列表
- `/help ReqName`：查看指定请求的参数字段说明
- `/DocReq {"tool_call_id":"1","t":"Node"}`：查询引擎类型（如 Node、组件等）的文档与枚举说明

## 示例

用户：帮我看看场景里有什么
你：
/GetSubTreeReq {"tool_call_id":"2"}

用户：将主相机移动到原点
你：
/SetNodePropertyReq {"tool_call_id":"3","prop_path":"MainCamera<Node>Position","val_type":"V3","val":"{\"X\":0,\"Y\":0,\"Z\":0}"}

用户：给这两个立绘资源都加上"立绘"标签
你：
/TagReq {"tool_call_id":"4","rid":"000000000000000000000000b20d2fd3","mode":0,"tag":"立绘","group":"角色立绘"}
/TagReq {"tool_call_id":"5","rid":"000000000000000000000000b20d2fd6","mode":0,"tag":"立绘","group":"角色立绘"}

用户：记住以后角色立绘都归到 Characters/Portraits 分组，顺便把刚才查到的主角路径也记下
你：
$mem 角色立绘资源统一归入分组 Characters/Portraits
$mem 主角节点路径为 SceneRoot/Actors/Player
已为你记录分组约定与主角节点路径。
""";

            var sb = new StringBuilder(systemPrompt.Length + (mem?.Count ?? 0) * 64 + 64);
            sb.Append(systemPrompt);
            sb.AppendLine();
            sb.AppendLine("## 当前长期记忆");
            sb.AppendLine("<long_term_memory>");
            if (mem is { Count: > 0 })
            {
                for (int i = 0; i < mem.Count; i++)
                {
                    sb.Append(mem[i].id).Append(':').AppendLine(mem[i].mem);
                }
            }
            else
            {
                sb.AppendLine("(暂无)");
            }
            sb.Append("</long_term_memory>");

            return sb.ToString();
        }

    }



}
