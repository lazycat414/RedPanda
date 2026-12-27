using RedPanda.LLM;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace RedPanda.WPF
{

    public class PendingImageItem
    {
        public string Url { get; set; }
        public ImageSource Thumbnail { get; set; }
    }


    public class ChatSessionSummaryVM : INotifyPropertyChanged
    {
        public readonly ChatSessionSummary summary;

        // 标记该会话的历史消息是否已经从磁盘加载过
        public bool IsMessagesLoaded { get; set; }

        public ChatSessionSummaryVM(ChatSessionSummary summary)
        {
            this.summary = summary;
        }

        public Guid Id => summary.ID;

        public string Title
        {
            get => summary.Title;
            set
            {
                if (summary.Title != value)
                {
                    summary.Title = value;
                    OnPropertyChanged();
                }
            }
        }

        public DateTime CreatedAt
        {
            get => summary.CreatedAt;
            set
            {
                if (summary.CreatedAt != value)
                {
                    summary.CreatedAt = value;
                    OnPropertyChanged();
                }
            }
        }

        public DateTime UpdatedAt
        {
            get => summary.UpdatedAt;
            set
            {
                if (summary.UpdatedAt != value)
                {
                    summary.UpdatedAt = value;
                    OnPropertyChanged();
                }
            }
        }

        private ObservableCollection<ChatMessageVM> _messages = [];
        public ObservableCollection<ChatMessageVM> Messages
        {
            get => _messages;
            set { _messages = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
