using System.Threading.Tasks;

namespace Autoclicker.Services;

public interface ICoordinatePicker
{
    /// <summary>
    /// Opens an interactive overlay across all monitors and returns the global coordinate
    /// clicked by the user, or <c>null</c> if the user cancels (e.g., by pressing Escape).
    /// </summary>
    Task<(int X, int Y)?> PickCoordinateAsync();

    /// <summary>
    /// Opens a two-step interactive overlay across all monitors so the user clicks a Drag start
    /// point (1/2) followed by a Drag end point (2/2), returning both global coordinates or
    /// <c>null</c> if cancelled.
    /// </summary>
    Task<((int StartX, int StartY) Start, (int EndX, int EndY) End)?> PickDragCoordinatesAsync();
}
