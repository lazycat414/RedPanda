using LazyCat.Core;
using RedPanda.LLM;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RedPanda.WPF
{

    public class ChatMessageVM : INotifyPropertyChanged
    {
        public readonly ChatMessage message;

        public ChatMessageVM(ChatMessage message)
        {
            this.message= message;
        }

        public bool IsSelf => message.IsSelf;
        public string SenderName => message.SenderName;

        public string Role => message.Role;
        public bool IsTool => string.Equals(message.Role, "tool", StringComparison.OrdinalIgnoreCase);

        public DateTime Timestamp => message.Timestamp;
        public string Content
        {
            get => message.Text;

            set { message.Text = value; OnPropertyChanged(); }
        }

        public List<string> ImageURL => message.ImageURL;

        public List<ImageSource> Images
        {
            get
            {
                if (ImageURL == null) return [];

                if (_Images == null)
                {
                    _Images = [];

                    foreach (var url in ImageURL)
                    {
                        if (string.IsNullOrEmpty(url)) continue;

                        try
                        {
                            _Images.Add(LoadThumbnail(url));
                        }
                        catch (Exception ex)
                        {
                            ILogger.GlobalLogger.Debug($"load thumbnail {url} fail");
                        }
                    }
                }


                return _Images;
            }
        }

        List<ImageSource> _Images;

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public static BitmapImage LoadThumbnail(string filePath, int maxWidth = 128)
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(filePath, UriKind.Absolute);
            bitmap.DecodePixelWidth = maxWidth;         // 按缩略图宽度解码，大幅省内存
            bitmap.CacheOption = BitmapCacheOption.OnLoad; // 读完立刻释放文件句柄
            bitmap.EndInit();
            bitmap.Freeze();                            // 冻结对象，允许跨线程使用且性能更好
            return bitmap;
        }

        public void AppendText(string delta)
        {
            if (string.IsNullOrEmpty(delta)) return;
            message.Text = (message.Text ?? string.Empty) + delta;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Content)));
        }

        public void SetText(string text)
        {
            if (message.Text == text) return;
            message.Text = text ?? string.Empty;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Content)));
        }
    }
}
