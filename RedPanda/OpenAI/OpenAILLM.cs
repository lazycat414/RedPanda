using RedPanda.LLM;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RedPanda.OpenAI
{
    internal class OpenAILLM : BaseHttpLLM
    {
        public OpenAILLM()
        {
            BaseUrl = "https://api.openai.com/v1";
        }

        protected override string ProviderTag => "OpenAI";

        protected override string GetEndpoint() => $"{BaseUrl.TrimEnd('/')}/chat/completions";

        protected override void ConfigureRequest(HttpRequestMessage request)
        {
            if (!string.IsNullOrEmpty(ApiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
            }
        }

        protected override async Task<object> BuildRequestBodyAsync(List<ChatMessage> messages, string systemPrompt, CancellationToken token)
        {
            var apiMessages = new List<OpenAIMessage>(messages.Count + 1);

            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                apiMessages.Add(new OpenAIMessage { Role = SYSTEM, Content = systemPrompt });
            }

            foreach (var m in messages)
            {
                string role = m.Role switch
                {
                    ASSISTANT => ASSISTANT,
                    SYSTEM => SYSTEM,
                    _ => USER
                };

                object content = m.Text ?? string.Empty;

                if (m.ImageURL is { Count: > 0 })
                {
                    var parts = new List<object>();
                    if (!string.IsNullOrEmpty(m.Text))
                    {
                        parts.Add(new { type = "text", text = m.Text });
                    }

                    foreach (var url in m.ImageURL)
                    {
                        var b64 = await ReadImageBase64Async(url, token);
                        if (b64 != null)
                        {
                            var mime = GetImageMimeType(url);
                            parts.Add(new
                            {
                                type = "image_url",
                                image_url = new { url = $"data:{mime};base64,{b64}" }
                            });
                        }
                    }

                    if (parts.Count > 0) content = parts;
                }

                apiMessages.Add(new OpenAIMessage { Role = role, Content = content });
            }

            return new OpenAIChatRequest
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

            if (!line.StartsWith("data:", StringComparison.Ordinal))
                return false;

            var payload = line[5..].Trim();
            if (payload == "[DONE]")
            {
                isDone = true;
                return true;
            }

            try
            {
                var chunk = JsonSerializer.Deserialize<OpenAIStreamResponse>(payload, JsonOptions);
                if (chunk == null) return false;

                error = chunk.Error?.Message;
                delta = chunk.Choices?.FirstOrDefault()?.Delta?.Content;
                return true;
            }
            catch
            {
                return false;
            }
        }

        #region DTO

        private class OpenAIChatRequest
        {
            [JsonPropertyName("model")] public string Model { get; set; }
            [JsonPropertyName("messages")] public List<OpenAIMessage> Messages { get; set; }
            [JsonPropertyName("stream")] public bool Stream { get; set; }

            [JsonPropertyName("enable_thinking")] public bool EnableThinking { get; set; }
        }

        private class OpenAIMessage
        {
            [JsonPropertyName("role")] public string Role { get; set; }
            [JsonPropertyName("content")] public object Content { get; set; }
        }

        private class OpenAIStreamResponse
        {
            [JsonPropertyName("choices")] public List<OpenAIChoice> Choices { get; set; }
            [JsonPropertyName("error")] public OpenAIError Error { get; set; }
        }

        private class OpenAIChoice
        {
            [JsonPropertyName("delta")] public OpenAIDelta Delta { get; set; }
        }

        private class OpenAIDelta
        {
            [JsonPropertyName("content")] public string Content { get; set; }
        }

        private class OpenAIError
        {
            [JsonPropertyName("message")] public string Message { get; set; }
        }

        #endregion
    }
}