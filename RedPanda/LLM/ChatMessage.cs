using System;
using System.Collections.Generic;
using System.Text;

namespace RedPanda.LLM
{
    public class ChatMessage
    {
        public Guid ID { get; set; } = Guid.NewGuid();

        public bool IsSelf { get; set; }

        public string SenderName { get; set; }    // 谁说的

        public string Role { get; set; }

        public DateTime Timestamp { get; set; }     // 可选：发送时间

        public string Text { get; set; }

        public List<string> ImageURL { get; set; }
    }

    public class ChatSessionSummary
    {
        public Guid ID { get; set; } = Guid.NewGuid();
        public string Title { get; set; } = "新对话";   // 可取第一条提问的前 15 个字
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime UpdatedAt { get; set; } = DateTime.Now;

        public string Provider;

        public string Model;

        public uint MemID = 1;
    }

    public class ChatSessionData
    {
        public Guid SessionId { get; set; }

        public List<ChatMessage> Messages { get; set; } = [];

        public List<LMem> Memory { get; set; } = [];
    }

}
