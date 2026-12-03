using System.Numerics;

namespace Ghost.Editor.Core.Rendering;

/// <summary>
/// UI-agnostic per-frame pointer, modifier, and camera navigation input snapshot consumed by <see cref="Systems.EditorCameraControllerSystem"/>.
/// </summary>
public struct ViewportInputFrame
{
    public Vector2 PointerDelta;
    public float MouseWheel;
    public bool IsLeftDown;
    public bool IsRightDown;
    public bool IsMiddleDown;
    public bool IsAltDown;
    public bool IsShiftDown;
    public bool IsCtrlDown;
    public bool WantTextInput;
    public bool MoveForward;
    public bool MoveBackward;
    public bool MoveLeft;
    public bool MoveRight;
    public bool MoveUp;
    public bool MoveDown;
    public bool FrameSelectedPressed;
}
