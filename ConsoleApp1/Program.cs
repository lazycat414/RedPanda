using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace ConsoleApp1
{
    internal class Program
    {
        static async Task Main(string[] args)
        {
            try
            {
                var transport = new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = new Uri("http://127.0.0.1:18800/mcp"),
                    TransportMode = HttpTransportMode.StreamableHttp,
                    ConnectionTimeout = TimeSpan.FromSeconds(10)
                });

                await using var client = await McpClient.CreateAsync(transport);

                //// 1. 验证对外只暴露了 help 和 call 两个工具
                //var tools = await client.ListToolsAsync();
                //Console.WriteLine("Tools: " + string.Join(", ", tools.Select(t => t.Name)));
                //Check(tools.Any(t => t.Name == "help"), "应包含 help 工具");
                //Check(tools.Any(t => t.Name == "call"), "应包含 call 工具");

                // 2. 测试 help：批量查 GetNodeDetailReq 的参数定义
                var helpResult = await client.CallToolAsync("help", new Dictionary<string, object?>
                {
                    ["names"] = new string[] { "NodeCURD", "AddComponentReq", "SetNodePropertyReq", "GetSubTreeReq", "GetEditorStateReq", "GetResourceListReq", "SpawnAssetReq", "ToolCmdReq", "ScreenshootReq", "SetEditorCameraReq", "SceneReq", "GetComponentTypesReq", "DocReq" }
                });
                Check(helpResult.IsError != true, "help(GetNodeDetailReq) 不应报错");
                Console.WriteLine("\nhelp(GetNodeDetailReq):\n" + GetFirstText(helpResult));

                //// 3. 测试 call：调一个无参同步请求（如获取已打开场景列表）
                //var sceneResult = await client.CallToolAsync("call", new Dictionary<string, object?>
                //{
                //    ["req_name"] = "GetOpenedSceneReq"
                //});
                //Check(sceneResult.IsError != true, "GetOpenedSceneReq 不应报错");
                //Console.WriteLine("\nGetOpenedSceneReq:\n" + GetFirstText(sceneResult));

                //// 4. 测试防呆：故意漏传必填参数调用 AddComponentReq，验证报错中带自愈 Schema
                //var badResult = await client.CallToolAsync("call", new Dictionary<string, object?>
                //{
                //    ["req_name"] = "AddComponentReq",
                //    ["args"] = JsonSerializer.Deserialize<JsonElement>("{}")
                //});
                //Check(badResult.IsError == true, "缺少必填参数时应返回 IsError = true");
                //Console.WriteLine("\nMissing required error:\n" + GetFirstText(badResult));

                //// 5. 测试拦截：确认内部 ChatReq 不会被 MCP 调通
                //var blockedResult = await client.CallToolAsync("call", new Dictionary<string, object?>
                //{
                //    ["req_name"] = "ChatReq"
                //});
                //Check(blockedResult.IsError == true, "ChatReq 应被拦截并返回 IsError = true");
                //Console.WriteLine("\nBlocked ChatReq:\n" + GetFirstText(blockedResult));

                //// 6. （可选）测试截图多模态返回 ImageContentBlock
                //var shotResult = await client.CallToolAsync("call", new Dictionary<string, object?>
                //{
                //    ["req_name"] = "ScreenshootReq"
                //});
                //var hasImage = shotResult.Content.OfType<ImageContentBlock>().Any();
                //Console.WriteLine($"\nScreenshootReq hasImage={hasImage}, text={GetFirstText(shotResult)}");

                Console.WriteLine("\n=== 全部测试完成 ===");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\n[ERROR] 执行异常:\n{ex}");
            }

            Console.ReadKey();
        }

        private static string GetFirstText(CallToolResult res) =>
            res.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? string.Empty;

        private static void Check(bool condition, string message)
        {
            Console.WriteLine(condition ? $"[PASS] {message}" : $"[FAIL] {message}");
        }
    }
}