using RedPanda.LLM;
using RedPanda.Reqs;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Key = System.Windows.Input.Key;

namespace RedPanda.WPF
{
    public class ChatSettingsVM : INotifyPropertyChanged
    {
        private bool _suppressSave;
        private bool _isLoaded;

        private int _maxAutoSteps = ChatConfig.DefaultMaxAutoSteps;
        public int MaxAutoSteps
        {
            get => _maxAutoSteps;
            set
            {
                int clamped = Math.Clamp(value, ChatConfig.MinAutoSteps, ChatConfig.MaxAutoStepsLimit);
                if (_maxAutoSteps != clamped)
                {
                    _maxAutoSteps = clamped;
                    OnPropertyChanged();
                    SaveIfReady();
                }
            }
        }

        private bool _enableThinkingMode = true;
        public bool EnableThinkingMode
        {
            get => _enableThinkingMode;
            set
            {
                if (_enableThinkingMode != value)
                {
                    _enableThinkingMode = value;
                    OnPropertyChanged();
                    SaveIfReady();
                }
            }
        }

        private int _maxContextChars = ChatConfig.DefaultMaxContextChars;
        public int MaxContextChars
        {
            get => _maxContextChars;
            set
            {
                int clamped = Math.Clamp(value, ChatConfig.MinContextChars, ChatConfig.MaxContextCharsLimit);
                if (_maxContextChars != clamped)
                {
                    _maxContextChars = clamped;
                    OnPropertyChanged();
                    SaveIfReady();
                }
            }
        }

        private int _maxContextImages = ChatConfig.DefaultMaxContextImages;
        public int MaxContextImages
        {
            get => _maxContextImages;
            set
            {
                int clamped = Math.Clamp(value, ChatConfig.MinContextImages, ChatConfig.MaxContextImagesLimit);
                if (_maxContextImages != clamped)
                {
                    _maxContextImages = clamped;
                    OnPropertyChanged();
                    SaveIfReady();
                }
            }
        }

        private bool _hideToolMessages = false;
        public bool HideToolMessages
        {
            get => _hideToolMessages;
            set
            {
                if (_hideToolMessages != value)
                {
                    _hideToolMessages = value;
                    OnPropertyChanged();
                    SaveIfReady();
                }
            }
        }

        private bool _allowWriteCS = false;
        public bool AllowWriteCS
        {
            get => _allowWriteCS;
            set
            {
                if (_allowWriteCS != value)
                {
                    _allowWriteCS = value;
                    OnPropertyChanged();
                    SaveIfReady();
                }
            }
        }

        private bool _allowFileIO = false;
        public bool AllowFileIO
        {
            get => _allowFileIO;
            set
            {
                if (_allowFileIO != value)
                {
                    _allowFileIO = value;
                    OnPropertyChanged();
                    SaveIfReady();
                }
            }
        }

        private bool _allowHighRiskOperations = false;
        public bool AllowHighRiskOperations
        {
            get => _allowHighRiskOperations;
            set
            {
                if (_allowHighRiskOperations != value)
                {
                    _allowHighRiskOperations = value;
                    OnPropertyChanged();
                    SaveIfReady();
                }
            }
        }

        private bool _MCP = false;
        public bool MCP
        {
            get => _MCP;
            set
            {
                if (_MCP != value)
                {
                    _MCP = value;
                    OnPropertyChanged();
                    SaveIfReady();
                }
            }
        }

        public async Task LoadAsync()
        {
            var cfg = await IChatConfigService.Instance.LoadAsync();
            cfg.Normalize();

            _suppressSave = true;
            try
            {
                MaxAutoSteps = cfg.MaxAutoSteps;
                EnableThinkingMode = cfg.EnableThinkingMode;
                MaxContextChars = cfg.MaxContextChars;
                MaxContextImages = cfg.MaxContextImages;
                HideToolMessages = cfg.HideToolMessages;
                AllowWriteCS = cfg.AllowWriteCS;
                AllowFileIO = cfg.AllowFileIO;
                AllowHighRiskOperations = cfg.AllowHighRiskOperations;
                MCP = cfg.MCP;
                _isLoaded = true;
            }
            finally
            {
                _suppressSave = false;
            }
        }

        public void ResetToDefault()
        {
            var defaults = new ChatConfig();
            _suppressSave = true;
            try
            {
                MaxAutoSteps = defaults.MaxAutoSteps;
                EnableThinkingMode = defaults.EnableThinkingMode;
                MaxContextChars = defaults.MaxContextChars;
                MaxContextImages = defaults.MaxContextImages;
                HideToolMessages = defaults.HideToolMessages;
                AllowWriteCS = defaults.AllowWriteCS;
                AllowFileIO = defaults.AllowFileIO;
                AllowHighRiskOperations = defaults.AllowHighRiskOperations;
                MCP = defaults.MCP;
            }
            finally
            {
                _suppressSave = false;
            }
            SaveIfReady();
        }

        public ChatConfig ToConfig()
        {
            var cfg = new ChatConfig
            {
                MaxAutoSteps = MaxAutoSteps,
                EnableThinkingMode = EnableThinkingMode,
                MaxContextChars = MaxContextChars,
                MaxContextImages = MaxContextImages,
                HideToolMessages = HideToolMessages,
                AllowWriteCS = AllowWriteCS,
                AllowFileIO = AllowFileIO,
                AllowHighRiskOperations = AllowHighRiskOperations,
                MCP=MCP           
            };
            cfg.Normalize();
            return cfg;
        }

        private async void SaveIfReady()
        {
            if (_suppressSave || !_isLoaded) return;
            await IChatConfigService.Instance.SaveAsync(ToConfig());
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public partial class ChatSettingsView : UserControl
    {
        private const int ContextCharsStep = 16;

        public static readonly DependencyProperty SettingsProperty =
            DependencyProperty.Register(nameof(Settings), typeof(ChatSettingsVM), typeof(ChatSettingsView),
                new PropertyMetadata(null));

        public ChatSettingsVM Settings
        {
            get => (ChatSettingsVM)GetValue(SettingsProperty);
            set => SetValue(SettingsProperty, value);
        }

        public event EventHandler CloseRequested;

        public ChatSettingsView()
        {
            InitializeComponent();
        }

        public void CommitInputs()
        {
            CommitMaxAutoStepsInput();
            CommitMaxContextCharsInput();
            CommitMaxContextImagesInput();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            CommitInputs();
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        private void OnResetSettingsClick(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;

            Settings.ResetToDefault();
            if (MaxAutoStepsTextBox != null) MaxAutoStepsTextBox.Text = Settings.MaxAutoSteps.ToString();
            if (MaxContextCharsTextBox != null) MaxContextCharsTextBox.Text = Settings.MaxContextChars.ToString();
            if (MaxContextImagesTextBox != null) MaxContextImagesTextBox.Text = Settings.MaxContextImages.ToString();
        }

        private void OnDecreaseMaxStepsClick(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            CommitMaxAutoStepsInput();
            Settings.MaxAutoSteps--;
        }

        private void OnIncreaseMaxStepsClick(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            CommitMaxAutoStepsInput();
            Settings.MaxAutoSteps++;
        }

        private void OnDecreaseMaxContextCharsClick(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            CommitMaxContextCharsInput();
            Settings.MaxContextChars -= ContextCharsStep;
        }

        private void OnIncreaseMaxContextCharsClick(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            CommitMaxContextCharsInput();
            Settings.MaxContextChars += ContextCharsStep;
        }

        private void OnDecreaseMaxContextImagesClick(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            CommitMaxContextImagesInput();
            Settings.MaxContextImages--;
        }

        private void OnIncreaseMaxContextImagesClick(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            CommitMaxContextImagesInput();
            Settings.MaxContextImages++;
        }

        private void OnNumericPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = string.IsNullOrEmpty(e.Text) || !e.Text.All(char.IsDigit);
        }

        private void OnNumericPasting(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetDataPresent(typeof(string)))
            {
                var text = e.DataObject.GetData(typeof(string)) as string;
                if (string.IsNullOrEmpty(text) || !text.All(char.IsDigit))
                {
                    e.CancelCommand();
                }
            }
            else
            {
                e.CancelCommand();
            }
        }

        private void OnMaxStepsPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Settings == null) return;
            if (e.Key == Key.Enter)
            {
                CommitMaxAutoStepsInput();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                CommitMaxAutoStepsInput();
                Settings.MaxAutoSteps++;
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                CommitMaxAutoStepsInput();
                Settings.MaxAutoSteps--;
                e.Handled = true;
            }
        }

        private void OnMaxContextCharsPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Settings == null) return;
            if (e.Key == Key.Enter)
            {
                CommitMaxContextCharsInput();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                CommitMaxContextCharsInput();
                Settings.MaxContextChars += ContextCharsStep;
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                CommitMaxContextCharsInput();
                Settings.MaxContextChars -= ContextCharsStep;
                e.Handled = true;
            }
        }

        private void OnMaxContextImagesPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Settings == null) return;
            if (e.Key == Key.Enter)
            {
                CommitMaxContextImagesInput();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                CommitMaxContextImagesInput();
                Settings.MaxContextImages++;
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                CommitMaxContextImagesInput();
                Settings.MaxContextImages--;
                e.Handled = true;
            }
        }

        private void OnMaxStepsLostFocus(object sender, RoutedEventArgs e) => CommitMaxAutoStepsInput();
        private void OnMaxContextCharsLostFocus(object sender, RoutedEventArgs e) => CommitMaxContextCharsInput();
        private void OnMaxContextImagesLostFocus(object sender, RoutedEventArgs e) => CommitMaxContextImagesInput();

        private void CommitMaxAutoStepsInput()
        {
            if (Settings == null || MaxAutoStepsTextBox == null) return;
            if (int.TryParse(MaxAutoStepsTextBox.Text, out int val))
                Settings.MaxAutoSteps = val;
            MaxAutoStepsTextBox.Text = Settings.MaxAutoSteps.ToString();
        }

        private void CommitMaxContextCharsInput()
        {
            if (Settings == null || MaxContextCharsTextBox == null) return;
            if (int.TryParse(MaxContextCharsTextBox.Text, out int val))
                Settings.MaxContextChars = val;
            MaxContextCharsTextBox.Text = Settings.MaxContextChars.ToString();
        }

        private void CommitMaxContextImagesInput()
        {
            if (Settings == null || MaxContextImagesTextBox == null) return;
            if (int.TryParse(MaxContextImagesTextBox.Text, out int val))
                Settings.MaxContextImages = val;
            MaxContextImagesTextBox.Text = Settings.MaxContextImages.ToString();
        }
    }
}