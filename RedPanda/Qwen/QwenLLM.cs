using LazyCat.Core;
using RedPanda.OpenAI;

namespace RedPanda.Qwen
{
    internal class QwenLLM : OpenAILLM
    {
        public const string DashScopeBaseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1";
        public const string TokenPlanBaseUrl = "https://token-plan.maas.qianwenaiapi.com/compatible-mode/v1";

        public QwenLLM()
        {
            BaseUrl = TokenPlanBaseUrl;
            Model = "auto";
        }

        protected override string ProviderTag => "Qwen";

        protected override void ConfigureRequest(HttpRequestMessage request)
        {

            if (string.IsNullOrEmpty(ApiKey))
            {
                var KEY_FILE = REM.GetConfig().qwen_tokenplan_key_file;

                var path = Path.Combine(EM.GetPluginDir().FullName, KEY_FILE);
                if (!File.Exists(path))
                {
                    throw new InvalidOperationException($"api key file({KEY_FILE}) not found");
                }

                ApiKey = File.ReadAllText(path).Trim();
            }

            base.ConfigureRequest(request);
        }
    }
}