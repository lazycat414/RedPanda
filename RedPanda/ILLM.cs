using LazyCat.Core;
using RedPanda.LLM;
using RedPanda.Ollama;
using RedPanda.Qwen;
using System.Text;

namespace RedPanda
{
    public interface ILLM
    {
        void Chat(Guid session_id, List<ChatMessage> data, string system_prompt);


        bool Working { get; }

        string UserRole { get; }

        string Model { get; set; }

        Action<Guid, ChatMessage, bool> OnResponse { get; set; }
        void Cancel(Guid sessionId) { }

        bool Thinking { get; set; }

    }


    static public class LLMManager
    {
        public static Action<Guid, ChatMessage, bool> OnResponse
        {
            set
            {
                foreach(var l in llms)
                {
                    l.Value.OnResponse = value;
                }
            }
        }

        static readonly Dictionary<string, ILLM> llms = [];

        static LLMManager()
        {

            llms.Add("ollama", new OllamaLLM());
            llms.Add("qwen_tokenplan", new QwenLLM());
            llms.Add("miao", new MiaoLLM());
        }

        public static ILLM GetLLM(string p)
        {
            if(llms.TryGetValue(p,out var llm))
            {
                return llm;
            }

            return null;
        }
    }



    public class MiaoLLM : ILLM
    {
        public bool Working => false;

        public string UserRole => "user";

        public string Model { get; set; }
        public Action<Guid, ChatMessage, bool> OnResponse { get; set; }
        public bool Thinking{ get; set; }

        public const string ASSISTANT = "assistant";
        public const string USER = "user";
        public const string SYSTEM = "system";


        public void Chat(Guid session_id, List<ChatMessage> data, string system_prompt)
        {
            //OnResponse?.Invoke(session_id, new ChatMessage { IsSelf = false, Role = ASSISTANT, Text = data[^1].Text, Timestamp = DateTime.Now, SenderName = "miao" }, true);

            var r = Random.Shared.NextInt64(1, 5);

            StringBuilder sb = new();

            for (int i = 0; i < r; i++)
            {
                sb.Append("miao ");
            }

            OnResponse?.Invoke(session_id, new ChatMessage { IsSelf = false, Role = ASSISTANT, Text = sb.ToString(), Timestamp = DateTime.Now, SenderName = "miao" }, true);

            //ILogger.GlobalLogger.Info($"miao");
        }
    }
}
