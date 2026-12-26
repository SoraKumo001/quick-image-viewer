using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
namespace quick_image_viewer.Interfaces
{
    public interface IInputHandler
    {
        void HandlePointerPressed(object sender, PointerRoutedEventArgs e);
        void HandlePointerMoved(object sender, PointerRoutedEventArgs e);
        void HandlePointerReleased(object sender, PointerRoutedEventArgs e);
        void HandlePointerCaptureLost(object sender, PointerRoutedEventArgs e);
        void HandleKeyDown(object sender, KeyRoutedEventArgs e);
        void HandlePointerWheelChanged(object sender, PointerRoutedEventArgs e);
        void HandleDoubleTapped(object sender, DoubleTappedRoutedEventArgs e);
        void HandleDrop(object sender, DragEventArgs e);
        void HandleDragOver(object sender, DragEventArgs e);
    }
}
