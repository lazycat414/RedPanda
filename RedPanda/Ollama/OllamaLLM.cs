using RedPanda.LLM;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RedPanda.Ollama
{
    internal class OllamaLLM : BaseHttpLLM
    {
        public OllamaLLM()
        {
            //BaseUrl = "http://localhost:11434";

            var c = REM.GetConfig();
            BaseUrl = c.ollama;
        }

        protected override string ProviderTag => "Ollama";

        protected override string GetEndpoint() => $"{BaseUrl.TrimEnd('/')}/api/chat";

        protected override async Task<object> BuildRequestBodyAsync(List<ChatMessage> messages, string systemPrompt, CancellationToken token)
        {
            var apiMessages = new List<OllamaApiMessage>(messages.Count + 1);

            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                apiMessages.Add(new OllamaApiMessage { Role = SYSTEM, Content = systemPrompt });
            }

            foreach (var m in messages)
            {
                string role = m.Role switch
                {
                    ASSISTANT => ASSISTANT,
                    SYSTEM => SYSTEM,
                    _ => USER
                };

                List<string> base64Images = null;
                if (m.ImageURL is { Count: > 0 })
                {
                    base64Images = [];
                    foreach (var url in m.ImageURL)
                    {
                        var b64 = await ReadImageBase64Async(url, token);
                        if (b64 != null) base64Images.Add(b64);
                    }
                    if (base64Images.Count == 0) base64Images = null;
                }

                apiMessages.Add(new OllamaApiMessage
                {
                    Role = role,
                    Content = m.Text ?? string.Empty,
                    Images = base64Images
                    
                });
            }

            return new OllamaChatRequest
            {
                Model = Model,
                Messages = apiMessages,
                Stream = true,
                 EnableThinking=Thinking
            };
        }

        protected override bool TryParseStreamLine(string line, out string delta, out bool isDone, out string error)
        {
            delta = null;
            isDone = false;
            error = null;

            try
            {
                var chunk = JsonSerializer.Deserialize<OllamaChatResponse>(line, JsonOptions);
                if (chunk == null) return false;

                error = chunk.Error;
                delta = chunk.Message?.Content;
                isDone = chunk.Done;
                return true;
            }
            catch
            {
                return false;
            }
        }

        protected override string ParseHttpError(string rawError)
        {
            try
            {
                var err = JsonSerializer.Deserialize<OllamaChatResponse>(rawError, JsonOptions);
                if (!string.IsNullOrEmpty(err?.Error)) return err.Error;
            }
            catch { }
            return rawError;
        }

        #region DTO

        private class OllamaChatRequest
        {
            [JsonPropertyName("model")] public string Model { get; set; }
            [JsonPropertyName("messages")] public List<OllamaApiMessage> Messages { get; set; }
            [JsonPropertyName("stream")] public bool Stream { get; set; }

            [JsonPropertyName("enable_thinking")] public bool EnableThinking { get; set; }
        }

        private class OllamaApiMessage
        {
            [JsonPropertyName("role")] public string Role { get; set; }
            [JsonPropertyName("content")] public string Content { get; set; }

            [JsonPropertyName("images")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public List<string> Images { get; set; }
        }

        private class OllamaChatResponse
        {
            [JsonPropertyName("message")] public OllamaApiMessage Message { get; set; }
            [JsonPropertyName("done")] public bool Done { get; set; }
            [JsonPropertyName("error")] public string Error { get; set; }
        }

        #endregion
    }
}