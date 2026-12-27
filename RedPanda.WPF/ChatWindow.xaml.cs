using LazyCat.Core;
using LazyCat.Core.Event;
using LazyCat.Net;
using RedPanda.LLM;
using RedPanda.Reqs;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Environment = System.Environment;
using Key = System.Windows.Input.Key;

namespace RedPanda.WPF
{
    public class ModelItemVM : INotifyPropertyChanged
    {
        public string Provider { get; set; }
        public string Name { get; set; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public class ModelProviderVM
    {
        public string Name { get; set; }
        public ObservableCollection<ModelItemVM> Models { get; } = [];
    }

    public partial class ChatWindow : Window, INotifyPropertyChanged, IEventHandler<ResEvent>, IEventHandler<ChatNote>
    {
        private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"
        };

        private readonly ConcurrentDictionary<ulong, TaskCompletionSource<BaseRes>> _pendingRpcs = [];
        private bool _isInitialized;

        public ChatSettingsVM Settings { get; } = new();
        public ObservableCollection<ChatSessionSummaryVM> Sessions { get; } = [];
        public ObservableCollection<PendingImageItem> PendingImages { get; } = [];
        public ObservableCollection<ModelProviderVM> ModelProviders { get; } = [];

        public ObservableCollection<ChatMessageVM> Messages => CurrentSession?.Messages;

        private ChatSessionSummaryVM _currentSession;
        public ChatSessionSummaryVM CurrentSession
        {
            get => _currentSession;
            set
            {
                _currentSession = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Messages));
            }
        }

        private ModelProviderVM _activeProvider;
        public ModelProviderVM ActiveProvider
        {
            get => _activeProvider;
            set
            {
                if (_activeProvider != value)
                {
                    _activeProvider = value;
                    OnPropertyChanged();
                }
            }
        }

        private ModelItemVM _selectedModel;
        public ModelItemVM SelectedModel
        {
            get => _selectedModel;
            set
            {
                if (_selectedModel != value)
                {
                    if (_selectedModel != null) _selectedModel.IsSelected = false;
                    _selectedModel = value;
                    if (_selectedModel != null) _selectedModel.IsSelected = true;

                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SelectedModelDisplay));
                }
            }
        }

        public string SelectedModelDisplay => SelectedModel != null
            ? $"{SelectedModel.Provider} / {SelectedModel.Name}"
            : "选择模型";

        private bool _isDrawerOpen;
        public bool IsDrawerOpen
        {
            get => _isDrawerOpen;
            set { _isDrawerOpen = value; OnPropertyChanged(); }
        }

        private bool _isSettingsOpen;
        public bool IsSettingsOpen
        {
            get => _isSettingsOpen;
            set
            {
                if (_isSettingsOpen != value)
                {
                    _isSettingsOpen = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _sendable = true;
        public bool Sendable
        {
            get => _sendable;
            set
            {
                if (_sendable != value)
                {
                    _sendable = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _isWorking;
        public bool IsWorking
        {
            get => _isWorking;
            set
            {
                if (_isWorking != value)
                {
                    _isWorking = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _isCanceling;
        public bool IsCanceling
        {
            get => _isCanceling;
            set
            {
                if (_isCanceling != value)
                {
                    _isCanceling = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private readonly ConcurrentQueue<ChatNote> _incomingNotes = new();
        private readonly DispatcherTimer _noteFlushTimer;
        private int _flushScheduled;
        private int _scrollScheduled;
        private long _lastFlushTick;

        const int UPDATE_MS = 17;

        public ChatWindow()
        {
            InitializeComponent();
            DataContext = this;

            _noteFlushTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(UPDATE_MS)
            };

            _noteFlushTimer.Tick += (_, _) =>
            {
                _noteFlushTimer.Stop();
                FlushIncomingNotes();
            };

            EShared.EventBus.Reg(this);
        }

        private async void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (_isInitialized) return;
            _isInitialized = true;

            await Settings.LoadAsync();
            await LoadModelsAsync();
            await RefreshSessionListAsync();

            if (Sessions.Count > 0)
            {
                await SwitchSessionAsync(Sessions[0]);
            }
            else
            {
                CreateNewSession();
            }
        }

        #region RPC 通用封装

        private async Task<TRes> RpcAsync<TRes>(BaseReq req) where TRes : BaseRes
        {
            var id = CEM.RPC(req);

            var tcs = new TaskCompletionSource<BaseRes>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingRpcs[id] = tcs;
            CMDInterceptor.Instance?.RegRes(id, req.TimeOut);

            var res = await tcs.Task;
            return res as TRes;
        }

        private void FireRpc(BaseReq req)
        {
            var id = CEM.RPC(req);
            CMDInterceptor.Instance?.RegRes(id, req.TimeOut);
        }

        void IEventHandler<ResEvent>.Handle(ResEvent e)
        {
            if (_pendingRpcs.TryRemove(e.cmd.RPCID, out var tcs))
            {
                tcs.TrySetResult(e.cmd);
            }
        }

        #endregion

        #region 配置页开关

        private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
        {
            IsDrawerOpen = false;
            IsSettingsOpen = true;
        }

        private void OnSettingsCloseRequested(object sender, EventArgs e)
        {
            IsSettingsOpen = false;
        }

        #endregion

        #region 模型选择（二级列表数据获取与交互）

        /// <summary>
        /// 模型列表获取函数：一级为接口名，二级为该接口下的模型列表
        /// </summary>
        private Task<List<ModelProviderVM>> FetchModelProvidersAsync()
        {
            // TODO: 替换为真实的数据获取逻辑（例如通过 RpcAsync 向引擎拉取可用接口与模型）
            var providers = new List<ModelProviderVM>();

            var config = REM.GetConfig();

            if (config.ollama_model?.Length > 0)
            {
                providers.Add(CreateProvider("ollama", config.ollama_model));
            }

            providers.Add(CreateProvider("qwen_tokenplan", ["qwen4-max", "qwen3.8-max", "qwen3.8-flash"]));
            providers.Add(CreateProvider("miao", ["miao"]));

            return Task.FromResult(providers);
        }

        private static ModelProviderVM CreateProvider(string providerName, IEnumerable<string> modelNames)
        {
            var provider = new ModelProviderVM { Name = providerName };
            foreach (var modelName in modelNames)
            {
                provider.Models.Add(new ModelItemVM
                {
                    Provider = providerName,
                    Name = modelName
                });
            }
            return provider;
        }

        public async Task LoadModelsAsync()
        {
            var prevProvider = SelectedModel?.Provider;
            var prevModel = SelectedModel?.Name;

            var list = await FetchModelProvidersAsync();
            ModelProviders.Clear();
            if (list != null)
            {
                foreach (var p in list)
                {
                    ModelProviders.Add(p);
                }
            }

            ModelItemVM targetModel = null;
            if (!string.IsNullOrEmpty(prevProvider) && !string.IsNullOrEmpty(prevModel))
            {
                targetModel = ModelProviders
                    .FirstOrDefault(p => p.Name == prevProvider)?
                    .Models.FirstOrDefault(m => m.Name == prevModel);
            }

            targetModel ??= ModelProviders.FirstOrDefault(p => p.Models.Count > 0)?.Models.FirstOrDefault();
            if (targetModel != null)
            {
                SelectedModel = targetModel;
                ActiveProvider = ModelProviders.FirstOrDefault(p => p.Name == targetModel.Provider);
            }
            else
            {
                ActiveProvider = ModelProviders.FirstOrDefault();
            }
        }

        private void OnModelSelectorClick(object sender, RoutedEventArgs e)
        {
            if (SelectedModel != null)
            {
                ActiveProvider = ModelProviders.FirstOrDefault(p => p.Name == SelectedModel.Provider)
                                 ?? ModelProviders.FirstOrDefault();
            }
            ModelPopup.IsOpen = true;
        }

        private void OnProviderItemMouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ModelProviderVM provider)
            {
                ActiveProvider = provider;
            }
        }

        private void OnModelItemClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ModelItemVM model)
            {
                SelectedModel = model;
                ModelPopup.IsOpen = false;
                OnModelChanged(model);
            }
        }

        private void OnModelChanged(ModelItemVM model)
        {
            // 如果需要在切换模型时立即做额外处理，写在这里
        }

        #endregion

        #region 会话管理（向引擎拉取 / 切换 / 删除 / 抽屉）

        private async Task RefreshSessionListAsync()
        {
            var res = await RpcAsync<GetChatSessionsRes>(new GetChatSessionsReq());
            if (res == null || !res.success) return;

            Sessions.Clear();
            foreach (var s in res.list)
            {
                Sessions.Add(new ChatSessionSummaryVM(s));
            }
        }

        private void OnToggleDrawerClick(object sender, RoutedEventArgs e)
            => IsDrawerOpen = !IsDrawerOpen;

        private void OnCloseDrawerClick(object sender, MouseButtonEventArgs e)
            => IsDrawerOpen = false;

        private void OnNewSessionClick(object sender, RoutedEventArgs e)
        {
            CreateNewSession();
            IsDrawerOpen = false;
            SettingsView.CommitInputs();
            IsSettingsOpen = false;
            InputTextBox.Focus();
        }

        private async void OnSessionItemClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ChatSessionSummaryVM target)
            {
                IsDrawerOpen = false;
                if (CurrentSession?.Id != target.Id)
                {
                    await SwitchSessionAsync(target);
                }
            }
        }

        private async void OnDeleteSessionClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is ChatSessionSummaryVM target)
            {
                Sessions.Remove(target);
                await RpcAsync<BaseRes>(new DeleteChatSessionReq { session_id = target.Id });

                if (CurrentSession?.Id == target.Id)
                {
                    if (Sessions.Count > 0)
                        await SwitchSessionAsync(Sessions[0]);
                    else
                        CreateNewSession();
                }
            }
        }

        private void CreateNewSession()
        {
            if (CurrentSession != null && CurrentSession.Messages.Count == 0 && !Sessions.Contains(CurrentSession))
            {
                IsWorking = false;
                IsCanceling = false;
                Sendable = true;
                return;
            }

            CurrentSession = new ChatSessionSummaryVM(new ChatSessionSummary { Title = "新对话" })
            {
                IsMessagesLoaded = true
            };
            PendingImages.Clear();
            IsWorking = false;
            IsCanceling = false;
            Sendable = true;
        }

        private async Task SwitchSessionAsync(ChatSessionSummaryVM target)
        {
            CurrentSession = target;
            PendingImages.Clear();
            IsWorking = false;
            IsCanceling = false;
            Sendable = false; // 拉取期间暂时锁定，拉完按服务端 is_working 恢复

            var res = await RpcAsync<GetChatMessagesRes>(new GetChatMessagesReq { session_id = target.Id });

            // 防止异步拉取期间用户又切到了别的会话
            if (res != null && res.success)
            {
                target.Messages.Clear();
                foreach (var m in res.list)
                {
                    target.Messages.Add(new ChatMessageVM(m));
                }

                if (!string.IsNullOrEmpty(res.provider) && !string.IsNullOrEmpty(res.model))
                {
                    var mp = ModelProviders.FirstOrDefault(t => t.Name == res.provider)?.Models.FirstOrDefault(t => t.Name == res.model);
                    if (mp != null)
                    {
                        SelectedModel = mp;
                    }
                }

                target.IsMessagesLoaded = true;

                if (CurrentSession?.Id == target.Id)
                {
                    IsWorking = res.is_working;
                    IsCanceling = false;
                    Sendable = !res.is_working;
                    await Dispatcher.InvokeAsync(() => ChatScrollViewer.ScrollToEnd(), DispatcherPriority.Loaded);
                }
            }
            else if (CurrentSession?.Id == target.Id)
            {
                IsWorking = false;
                IsCanceling = false;
                Sendable = true;
            }
        }

        #endregion

        #region 接收引擎推送（ChatNote：防卡顿批量节流渲染）

        void IEventHandler<ChatNote>.Handle(ChatNote e)
        {

           // ILogger.GlobalLogger.Info($"miao2");

            _incomingNotes.Enqueue(e);

            if (Interlocked.Exchange(ref _flushScheduled, 1) == 0)
            {
                Dispatcher.InvokeAsync(ScheduleOrFlushNotes, NotePriority);
            }
        }

        private void ScheduleOrFlushNotes()
        {
            long now = Environment.TickCount64;
            if (now - _lastFlushTick >= UPDATE_MS)
            {
                _noteFlushTimer.Stop();
                FlushIncomingNotes();
            }
            else if (!_noteFlushTimer.IsEnabled)
            {
                _noteFlushTimer.Start();
            }
        }

        private void FlushIncomingNotes()
        {
            _lastFlushTick = Environment.TickCount64;
            Interlocked.Exchange(ref _flushScheduled, 0);

            if (_incomingNotes.IsEmpty) return;

            var batch = new List<ChatNote>();
            while (_incomingNotes.TryDequeue(out var item))
            {
                batch.Add(item);
            }

            bool needScroll = false;

            for (int i = 0; i < batch.Count; i++)
            {
                var e = batch[i];

                if (e.is_delta && e.msg != null)
                {
                    // 把同一批里同一条消息的连续分片合并成一次 Text 更新
                    StringBuilder sb = null;
                    bool lastWorking = e.is_working;

                    while (i + 1 < batch.Count)
                    {
                        var next = batch[i + 1];
                        if (next.is_delta && next.msg != null
                            && next.session_id == e.session_id
                            && next.msg.ID == e.msg.ID)
                        {
                            sb ??= new StringBuilder(e.msg.Text ?? string.Empty);
                            sb.Append(next.msg.Text);
                            lastWorking = next.is_working;
                            i++;
                        }
                        else
                        {
                            break;
                        }
                    }

                    string mergedText = sb != null ? sb.ToString() : e.msg.Text;
                    if (ApplyNoteToSession(e.session_id, e.msg, isDelta: true, mergedText, e.res_urls, lastWorking))
                    {
                        needScroll = true;
                    }
                }
                else
                {
                    if (ApplyNoteToSession(e.session_id, e.msg, isDelta: false, e.msg?.Text, e.res_urls, e.is_working))
                    {
                        needScroll = true;
                    }
                }
            }

            if (needScroll && Interlocked.Exchange(ref _scrollScheduled, 1) == 0)
            {
                Dispatcher.InvokeAsync(() =>
                {
                    Interlocked.Exchange(ref _scrollScheduled, 0);
                    if (Visibility == Visibility.Visible)
                    {
                        ChatScrollViewer.ScrollToEnd();
                    }
                });
            }

            //ILogger.GlobalLogger.Info($"miao3");
        }

        const DispatcherPriority NotePriority = DispatcherPriority.Render;

        private bool ApplyNoteToSession(Guid sessionId, ChatMessage msg, bool isDelta, string text, string[] resUrls, bool isWorking)
        {
            bool touchedCurrent = false;

            var target = Sessions.FirstOrDefault(s => s.Id == sessionId)
                            ?? (CurrentSession?.Id == sessionId ? CurrentSession : null);

            if (target != null && msg != null)
            {
                var existing = target.Messages.FirstOrDefault(m => m.message.ID == msg.ID);
                if (existing != null)
                {
                    if (isDelta)
                        existing.AppendText(text);
                    else
                        existing.SetText(text);
                }
                else if (!isDelta || !string.IsNullOrEmpty(text))
                {
                    if (!isDelta && (msg.ImageURL == null || msg.ImageURL.Count == 0) && resUrls is { Length: > 0 })
                    {
                        msg.ImageURL = EM.GetImges(resUrls);
                    }

                    if (isDelta)
                    {
                        msg = new ChatMessage
                        {
                            ID = msg.ID,
                            IsSelf = msg.IsSelf,
                            Role = msg.Role,
                            SenderName = msg.SenderName,
                            Timestamp = msg.Timestamp,
                            Text = text
                        };
                    }

                    target.Messages.Add(new ChatMessageVM(msg));
                }

                if (CurrentSession?.Id == sessionId && Visibility == Visibility.Visible)
                {
                    touchedCurrent = true;
                }
            }

            if (CurrentSession?.Id == sessionId)
            {
                IsWorking = isWorking;
                if (!isWorking) IsCanceling = false;
                Sendable = !isWorking;
            }

            return touchedCurrent;
        }

        #endregion

        #region 拖拽图片与发送 / 取消 / 大图触发

        private void OnInputPreviewDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                bool hasImage = files != null && files.Any(IsImageFile);
                e.Effects = hasImage ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            }
        }

        private void OnInputPreviewDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files == null) return;

            foreach (var file in files.Where(IsImageFile))
            {
                if (PendingImages.Any(x => string.Equals(x.Url, file, StringComparison.OrdinalIgnoreCase)))
                    continue;

                try
                {
                    PendingImages.Add(new PendingImageItem
                    {
                        Url = file,
                        Thumbnail = ChatMessageVM.LoadThumbnail(file, 128)
                    });

      
                }
                catch { }
            }

            e.Handled = true;
            InputTextBox.Focus();
        }

        private static bool IsImageFile(string path)
        {
            return System.IO.File.Exists(path)
                && ImageExtensions.Contains(System.IO.Path.GetExtension(path));
        }

        private void OnRemovePendingImage(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is PendingImageItem item)
            {
                PendingImages.Remove(item);
            }
        }

        private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                SendMessage();
            }
        }

        private void OnSendClick(object sender, RoutedEventArgs e) => SendMessage();



        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            if (CurrentSession == null || !IsWorking || IsCanceling) return;

            IsCanceling = true;
            FireRpc(new CancelChatReq { session_id = CurrentSession.Id });
        }

        private void SendMessage()
        {
            if (!Sendable || IsWorking || CurrentSession == null) return;

            var text = InputTextBox.Text.Trim();
            if (string.IsNullOrEmpty(text) && PendingImages.Count == 0) return;

            // 1. 置顶 & 标题
            if (!Sessions.Contains(CurrentSession))
            {
                Sessions.Insert(0, CurrentSession);
            }
            else
            {
                int idx = Sessions.IndexOf(CurrentSession);
                if (idx > 0) Sessions.Move(idx, 0);
            }

            if (CurrentSession.Title == "新对话")
            {
                CurrentSession.Title = !string.IsNullOrEmpty(text)
                    ? (text.Length > 16 ? text[..16] + "..." : text)
                    : "图片对话";
            }

            var imgUrls = PendingImages.Select(x => x.Url).ToList();

            if(imgUrls.Count>0)
            {
                var sb = new StringBuilder(text);
                sb.AppendJoin(Environment.NewLine, imgUrls);

                text= sb.ToString();
            }

            // 2. UI 立即上屏用户消息
            CurrentSession.Messages.Add(new ChatMessageVM(new ChatMessage
            {
                IsSelf = true,
                Role = "user",
                SenderName = "Me",
                Timestamp = DateTime.Now,
                Text = text,
                ImageURL = imgUrls
            }));

            InputTextBox.Clear();
            PendingImages.Clear();

            // 3. 发给引擎端 AgentSystem 执行（后续回复、流式输出和工具消息全由 ChatNote 推回）
            IsCanceling = false;
            IsWorking = true;
            Sendable = false;
            FireRpc(new ChatReq
            {
                session_id = CurrentSession.Id,
                title = CurrentSession.Title,
                msg = text,
                provider = SelectedModel?.Provider,
                model = SelectedModel?.Name,
                image_urls = imgUrls
            });

            Dispatcher.InvokeAsync(() => ChatScrollViewer.ScrollToEnd(), DispatcherPriority.Loaded);
        }

        private void OnImageClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ImageSource clickedImage)
            {
                var list = new List<ImageSource>();
                int index = 0;

                var itemsControl = FindVisualParent<ItemsControl>(fe);
                if (itemsControl != null)
                {
                    foreach (var item in itemsControl.Items)
                    {
                        if (item is ImageSource img)
                        {
                            if (ReferenceEquals(img, clickedImage))
                                index = list.Count;
                            list.Add(img);
                        }
                    }
                }

                if (list.Count == 0)
                {
                    list.Add(clickedImage);
                    index = 0;
                }

                ImagePreview.Show(list, index);
                e.Handled = true;
            }
        }

        private void OnPendingImageClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is PendingImageItem item)
            {
                var list = new List<ImageSource>();
                int index = 0;

                foreach (var p in PendingImages)
                {
                    if (ReferenceEquals(p, item))
                        index = list.Count;

                    var img = ImagePreviewOverlay.LoadImageFromPath(p.Url) ?? p.Thumbnail;
                    if (img != null) list.Add(img);
                }

                if (list.Count > 0)
                {
                    ImagePreview.Show(list, index);
                    e.Handled = true;
                }
            }
        }

        private static T FindVisualParent<T>(DependencyObject child) where T : DependencyObject
        {
            var parent = VisualTreeHelper.GetParent(child);
            while (parent != null)
            {
                if (parent is T typed) return typed;
                parent = VisualTreeHelper.GetParent(parent);
            }
            return null;
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (ImagePreview.HandleKeyDown(e))
            {
                e.Handled = true;
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            ImagePreview.Close();
            e.Cancel = true;
            Hide();
        }

        #endregion

        private void Screenshoot(object sender, RoutedEventArgs e)
        {
            InputTextBox.Text += $"{Environment.NewLine}/screenshoot";
        }
    }
}