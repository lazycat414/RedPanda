using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Key = System.Windows.Input.Key;

namespace RedPanda.WPF
{
    public partial class ImagePreviewOverlay : UserControl, INotifyPropertyChanged
    {
        private List<ImageSource> _previewImages = [];
        private int _previewIndex;
        private bool _isDraggingPreview;
        private Point _dragStartPoint;
        private Point _dragStartOffset;

        private bool _isImagePreviewOpen;
        public bool IsImagePreviewOpen
        {
            get => _isImagePreviewOpen;
            private set
            {
                if (_isImagePreviewOpen != value)
                {
                    _isImagePreviewOpen = value;
                    OnPropertyChanged();
                }
            }
        }

        private ImageSource _previewImage;
        public ImageSource PreviewImage
        {
            get => _previewImage;
            private set
            {
                if (_previewImage != value)
                {
                    _previewImage = value;
                    OnPropertyChanged();
                }
            }
        }

        private double _previewZoom = 1.0;
        public double PreviewZoom
        {
            get => _previewZoom;
            private set
            {
                double clamped = Math.Clamp(value, 0.5, 6.0);
                if (Math.Abs(_previewZoom - clamped) > 0.0001)
                {
                    _previewZoom = clamped;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(PreviewZoomText));
                }
            }
        }

        public string PreviewZoomText => $"{Math.Round(PreviewZoom * 100)}%";
        public bool HasMultiplePreviewImages => _previewImages.Count > 1;
        public string PreviewIndexText => _previewImages.Count > 1 ? $"{_previewIndex + 1} / {_previewImages.Count}" : string.Empty;

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public ImagePreviewOverlay()
        {
            InitializeComponent();
        }

        public void Show(IReadOnlyList<ImageSource> images, int index = 0)
        {
            if (images == null || images.Count == 0) return;

            _previewImages = [.. images];
            OnPropertyChanged(nameof(HasMultiplePreviewImages));
            ShowPreviewImageAt(Math.Clamp(index, 0, _previewImages.Count - 1));
            IsImagePreviewOpen = true;
        }

        public void Close()
        {
            if (!IsImagePreviewOpen) return;

            _isDraggingPreview = false;
            if (PreviewImageControl != null && PreviewImageControl.IsMouseCaptured)
            {
                PreviewImageControl.ReleaseMouseCapture();
            }

            IsImagePreviewOpen = false;
            PreviewImage = null;
            _previewImages.Clear();
            ResetPreviewTransform();
            OnPropertyChanged(nameof(HasMultiplePreviewImages));
            OnPropertyChanged(nameof(PreviewIndexText));
        }

        public bool HandleKeyDown(KeyEventArgs e)
        {
            if (!IsImagePreviewOpen) return false;

            if (e.Key == Key.Escape)
            {
                Close();
                return true;
            }
            if (e.Key == Key.Left && HasMultiplePreviewImages)
            {
                ShowPreviewImageAt(_previewIndex - 1);
                return true;
            }
            if (e.Key == Key.Right && HasMultiplePreviewImages)
            {
                ShowPreviewImageAt(_previewIndex + 1);
                return true;
            }

            return false;
        }

        public static ImageSource LoadImageFromPath(string path)
        {
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return null;

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                if (bmp.CanFreeze) bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private void ShowPreviewImageAt(int index)
        {
            if (_previewImages.Count == 0) return;

            _previewIndex = (index + _previewImages.Count) % _previewImages.Count;
            PreviewImage = ResolveFullImage(_previewImages[_previewIndex]);
            ResetPreviewTransform();
            OnPropertyChanged(nameof(PreviewIndexText));
        }

        private void ResetPreviewTransform()
        {
            PreviewZoom = 1.0;
            if (PreviewTranslateTransform != null)
            {
                PreviewTranslateTransform.X = 0;
                PreviewTranslateTransform.Y = 0;
            }
        }

        private void SetPreviewZoom(double targetZoom)
        {
            PreviewZoom = targetZoom;
            if (PreviewZoom <= 1.0 && PreviewTranslateTransform != null)
            {
                PreviewTranslateTransform.X = 0;
                PreviewTranslateTransform.Y = 0;
            }
        }

        private static ImageSource ResolveFullImage(ImageSource source)
        {
            if (source is BitmapImage bmp && bmp.UriSource != null)
            {
                try
                {
                    if (bmp.UriSource.IsFile)
                    {
                        return LoadImageFromPath(bmp.UriSource.LocalPath) ?? source;
                    }
                }
                catch
                {
                    return source;
                }
            }

            return source;
        }

        private void OnCloseImagePreviewMouseDown(object sender, MouseButtonEventArgs e) => Close();
        private void OnCloseImagePreviewClick(object sender, RoutedEventArgs e) => Close();
        private void OnZoomInImageClick(object sender, RoutedEventArgs e) => SetPreviewZoom(PreviewZoom * 1.25);
        private void OnZoomOutImageClick(object sender, RoutedEventArgs e) => SetPreviewZoom(PreviewZoom / 1.25);
        private void OnResetImageZoomClick(object sender, RoutedEventArgs e) => ResetPreviewTransform();

        private void OnPrevImageClick(object sender, RoutedEventArgs e)
        {
            if (HasMultiplePreviewImages) ShowPreviewImageAt(_previewIndex - 1);
        }

        private void OnNextImageClick(object sender, RoutedEventArgs e)
        {
            if (HasMultiplePreviewImages) ShowPreviewImageAt(_previewIndex + 1);
        }

        private void OnImagePreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!IsImagePreviewOpen) return;

            double factor = e.Delta > 0 ? 1.15 : 1.0 / 1.15;
            SetPreviewZoom(PreviewZoom * factor);
            e.Handled = true;
        }

        private void OnPreviewImageMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                if (Math.Abs(PreviewZoom - 1.0) < 0.01)
                    SetPreviewZoom(2.0);
                else
                    ResetPreviewTransform();

                e.Handled = true;
                return;
            }

            if (sender is IInputElement el && PreviewTranslateTransform != null)
            {
                _isDraggingPreview = true;
                _dragStartPoint = e.GetPosition(OverlayGrid);
                _dragStartOffset = new Point(PreviewTranslateTransform.X, PreviewTranslateTransform.Y);
                el.CaptureMouse();
                e.Handled = true;
            }
        }

        private void OnPreviewImageMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDraggingPreview || PreviewTranslateTransform == null) return;

            var pos = e.GetPosition(OverlayGrid);
            var delta = pos - _dragStartPoint;
            PreviewTranslateTransform.X = _dragStartOffset.X + delta.X;
            PreviewTranslateTransform.Y = _dragStartOffset.Y + delta.Y;
        }

        private void OnPreviewImageMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDraggingPreview) return;

            _isDraggingPreview = false;
            if (sender is IInputElement el && el.IsMouseCaptured)
            {
                el.ReleaseMouseCapture();
            }
            e.Handled = true;
        }
    }
}