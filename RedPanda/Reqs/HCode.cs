using LazyCat.Core;
using LazyCat.Net;
using RedPanda.LLM;
using System.Text.RegularExpressions;

namespace RedPanda.Reqs
{
    /// <summary>
    /// 写入代码
    /// </summary>
    public class WriteCSReq : BaseReq
    {
        /// <summary>
        /// 写入资源路径 例:res://test.cs
        /// </summary>
        required public string url;

        /// <summary>
        /// cs代码
        /// </summary>
        required public string content;
    }

    internal class HWriteCSReq : BaseReqHandler<WriteCSReq>
    {

        protected override BaseRes OnHandle(WriteCSReq req)
        {
            var config = IChatConfigService.Instance.Current;

            if (!config.AllowWriteCS)
            {
                throw new UnauthorizedAccessException("当前配置禁止写入 .cs 代码文件");
            }

            var filePath = CSPathHelper.GetSafeCSFilePath(req.url);
            var content = req.content ?? string.Empty;

            CSCodeSecurity.Validate(content, config.AllowFileIO, config.AllowHighRiskOperations);

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(filePath, content);

            return Success();
        }
    }


    internal static class CSPathHelper
    {
        public static string GetSafeCSFilePath(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"无效的 res 路径: {url}");
            }

            if (!url.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"仅支持 .cs 文件: {url}");
            }

            var rootPath = Path.GetFullPath(CEM.ToFilePath("res://"))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var fullPath = Path.GetFullPath(CEM.ToFilePath(url));

            if (!fullPath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException($"路径超出项目目录范围: {url}");
            }

            return fullPath;
        }
    }


    internal static class CSCodeSecurity
    {
        private readonly record struct SecurityRule(string Category, Regex Pattern);

        // 匹配字符串/字符字面量(组1保留) 或 注释(替换为空格，避免注释里的词汇误报)
        private static readonly Regex CommentAndStringRegex = new(
            @"(""""""[\s\S]*?""""""|@""(?:""""|[^""])*""|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*')|//[^\r\n]*|/\*[\s\S]*?\*/",
            RegexOptions.Compiled);

        // 文件相关操作规则（受 AllowFileOperations 开关控制）
        private static readonly SecurityRule[] FileOperationRules =
        [
            new("文件IO操作", new(@"\bSystem\.IO\.(File|FileInfo|FileStream|Directory|DirectoryInfo|StreamReader|StreamWriter|BinaryReader|BinaryWriter|FileSystemWatcher|DriveInfo)\b", RegexOptions.Compiled)),
        new("文件/目录静态调用", new(@"\b(File|Directory)\s*\.", RegexOptions.Compiled)),
        new("文件/目录类型", new(@"\b(FileInfo|FileStream|DirectoryInfo|StreamReader|StreamWriter|BinaryReader|BinaryWriter|FileSystemWatcher|DriveInfo)\b", RegexOptions.Compiled))
        ];

        // 始终禁止的高危操作规则
        private static readonly SecurityRule[] HighRiskRules =
        [
            // unsafe / 指针
            new("unsafe/指针操作", new(@"\b(unsafe|stackalloc)\b|\bfixed\s*\(", RegexOptions.Compiled)),

        // DllImport / 原生互操作
        new("DllImport/原生互操作", new(@"\bSystem\.Runtime\.InteropServices\b|\b(DllImport|DllImportAttribute|LibraryImport|LibraryImportAttribute|UnmanagedFunctionPointer|UnmanagedCallersOnly|Marshal|GCHandle|NativeLibrary)\b", RegexOptions.Compiled)),

        // Process / 进程与命令执行
        new("进程/命令执行(Process)", new(@"\bSystem\.Diagnostics\b|\bProcessStartInfo\b|\bnew\s+Process\b|\bProcess\s*\.\s*(Start|GetProcesses|GetProcessesByName|GetCurrentProcess|GetProcessById|EnterDebugMode|LeaveDebugMode)\b", RegexOptions.Compiled)),

        // Net / 网络请求与套接字
        new("网络操作(Net)", new(@"\bSystem\.Net\b|\b(HttpClient|WebClient|HttpWebRequest|HttpWebResponse|WebRequest|WebResponse|Socket|TcpClient|TcpListener|UdpClient|IPAddress|Dns|FtpWebRequest|SmtpClient|ClientWebSocket|WebSocket|HttpListener)\b", RegexOptions.Compiled)),

        // 反射 / 动态编译 / 注册表 / 进程退出（防止绕过静态检查）
        new("反射/动态加载", new(@"\bSystem\.Reflection\b|\b(Assembly|Activator|MethodInfo|ConstructorInfo|FieldInfo|PropertyInfo)\b|\bType\s*\.\s*GetType\b|\b(GetMethod|InvokeMember)\b", RegexOptions.Compiled)),
        new("动态编译/脚本引擎", new(@"\b(System\.CodeDom|Microsoft\.CSharp|Microsoft\.CodeAnalysis)\b", RegexOptions.Compiled)),
        new("系统环境/注册表/域", new(@"\b(Microsoft\.Win32|Registry|RegistryKey|AppDomain)\b|\bEnvironment\s*\.\s*(Exit|FailFast|SetEnvironmentVariable|GetEnvironmentVariable|GetEnvironmentVariables)\b", RegexOptions.Compiled))
        ];

        public static void Validate(string content, bool allowFileIO, bool allowHighRiskOperations)
        {
            if (string.IsNullOrEmpty(content) || (allowFileIO && allowHighRiskOperations))
            {
                return;
            }

            var codeWithoutComments = StripComments(content);

            if (!allowHighRiskOperations)
            {
                foreach (var rule in HighRiskRules)
                {
                    var match = rule.Pattern.Match(codeWithoutComments);
                    if (match.Success)
                    {
                        throw new UnauthorizedAccessException($"当前配置禁止写入高危代码 [{rule.Category}]: 检测到 \"{match.Value}\"");
                    }
                }
            }

            if (!allowFileIO)
            {
                foreach (var rule in FileOperationRules)
                {
                    var match = rule.Pattern.Match(codeWithoutComments);
                    if (match.Success)
                    {
                        throw new UnauthorizedAccessException($"当前配置禁止写入文件操作代码 [{rule.Category}]: 检测到 \"{match.Value}\"");
                    }
                }
            }
        }
        private static string StripComments(string code)
        {
            return CommentAndStringRegex.Replace(code, static m =>
                m.Groups[1].Success ? m.Value : " ");
        }
    }

}
