using LazyCat.Core;
using LazyCat.Net;
using RedPanda.Reqs;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RedPanda
{
    internal static class AgentReqHelper
    {
        private static readonly Regex TypeRegex = new(
            @"LazyCat\.Reqs\.([^,\s""']+),\s*LazyCat\.Reqs\b",
            RegexOptions.Compiled);

        public static string ReplaceLazyCatType(string input)
        {
            return string.IsNullOrEmpty(input) ? input : TypeRegex.Replace(input, "$1");
        }

        public static string SerializeCmd(BaseCmd cmd)
        {
            return ReplaceLazyCatType(CEM.Serialize<BaseCmd>(cmd));
        }

        public static List<string>? ExtractImagesFromRes(BaseRes res)
        {
            if (res is IContainImage ci)
                return EM.GetImges(ci.GetImgeURL());

            if (res.GetType().Name == "ScreenshootRes")
            {
                var fi = res.GetType().GetField("path");
                if (fi?.GetValue(res) is string value && !string.IsNullOrEmpty(value))
                    return [value];
            }

            return null;
        }

        public static (Text2ImageResultNote note, List<string> imageUrls) ProcessT2IOutput(
            AIJobStatus e, string toolCallId)
        {
            Text2ImageResultNote note = new()
            {
                tool_call_id = toolCallId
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

            return (note, EM.GetImges(note.res_paths));
        }

        public static ImageTo3DModelResultNote ProcessI23DOutput(
            AIJobStatus e, string toolCallId)
        {
            ImageTo3DModelResultNote note = new()
            {
                tool_call_id = toolCallId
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
                            if (!di.Exists) di.Create();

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

            return note;
        }
    }
}
