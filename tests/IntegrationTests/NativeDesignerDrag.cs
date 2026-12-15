using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>Native macOS drag with one event source and verified delivery to the IDE.</summary>
internal static class NativeDesignerDrag
{
    [StructLayout(LayoutKind.Sequential)]
    readonly struct Point(double x, double y) { public readonly double X = x, Y = y; }
    const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(CoreGraphics)] static extern IntPtr CGEventSourceCreate(uint state);
    [DllImport(CoreGraphics)] static extern IntPtr CGEventCreateMouseEvent(IntPtr source, uint type, Point point, uint button);
    [DllImport(CoreGraphics)] static extern IntPtr CGEventCreate(IntPtr source);
    [DllImport(CoreGraphics)] static extern Point CGEventGetLocation(IntPtr mouseEvent);
    [DllImport(CoreGraphics)] static extern void CGEventPost(uint tap, IntPtr mouseEvent);
    [DllImport(CoreGraphics)] static extern int CGWarpMouseCursorPosition(Point point);
    [DllImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGEventSourceButtonState(uint state, uint button);
    [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr value);

    static void Post(IntPtr source, uint type, double x, double y)
    {
        var mouseEvent = CGEventCreateMouseEvent(source, type, new Point(x, y), 0);
        Assert.NotEqual(IntPtr.Zero, mouseEvent);
        try { CGEventPost(0, mouseEvent); } finally { CFRelease(mouseEvent); }
    }

    static Point CursorPosition()
    {
        var mouseEvent = CGEventCreate(IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, mouseEvent);
        try { return CGEventGetLocation(mouseEvent); } finally { CFRelease(mouseEvent); }
    }

    public static async Task DragMacAsync(Func<string, object[], Task<JsonElement>> invoke, double fromX, double fromY, double toX, double toY)
    {
        var activated = await invoke("od.activate", []);
        Assert.True(activated.GetProperty("foregrounded").GetBoolean(), activated.ToString());
        Assert.False(CGEventSourceButtonState(0, 0), "Left mouse button is already held.");
        var source = CGEventSourceCreate(0);
        Assert.NotEqual(IntPtr.Zero, source);
        var pressed = false;
        try
        {
            Assert.Equal(0, CGWarpMouseCursorPosition(new Point(fromX, fromY)));
            // Warping moves the OS cursor but emits no mouse-move event. Notify the IDE as well,
            // otherwise its cached pointer position can still belong to the previous drag.
            Post(source, 5, fromX, fromY);
            await Task.Delay(600);
            var cursor = CursorPosition();
            Assert.True(Math.Abs(cursor.X - fromX) <= 2 && Math.Abs(cursor.Y - fromY) <= 2,
                $"Native cursor is at ({cursor.X}, {cursor.Y}) before press; expected ({fromX}, {fromY}).");
            Assert.True((await invoke("od.pointer-events", [true])).GetProperty("success").GetBoolean());
            Post(source, 1, fromX, fromY); pressed = true;
            await Task.Delay(400);
            var delivery = await invoke("od.pointer-events", [false]);
            Assert.True(delivery.GetProperty("count").GetInt32() > 0, "Native mouse-down was not delivered: " + delivery);
            AssertDelivery(delivery, fromX, fromY);
            Assert.True(CGEventSourceButtonState(0, 0), "Left mouse button was not held after press.");
            for (int step = 1; step <= 12; step++)
            {
                var t = step / 12.0;
                Post(source, 6, fromX + (toX - fromX) * t, fromY + (toY - fromY) * t);
                await Task.Delay(200);
                Assert.True(CGEventSourceButtonState(0, 0), "Left mouse button was released during drag at step " + step);
            }
            Post(source, 2, toX, toY); pressed = false;
            await Task.Delay(200);
            Assert.False(CGEventSourceButtonState(0, 0), "Left mouse button remained held after release.");
        }
        finally
        {
            if (pressed) Post(source, 2, toX, toY);
            CFRelease(source);
        }
    }

    public static void AssertDelivery(JsonElement delivery, double x, double y)
    {
        var first = delivery.GetProperty("events")[0].GetString()!.Split(' ', 2)[0].Split(',');
        var origin = delivery.GetProperty("clientOrigin");
        var actualX = double.Parse(first[0], CultureInfo.InvariantCulture) + origin.GetProperty("X").GetDouble();
        var actualY = double.Parse(first[1], CultureInfo.InvariantCulture) + origin.GetProperty("Y").GetDouble();
        Assert.True(Math.Abs(actualX - x) <= 2 && Math.Abs(actualY - y) <= 2,
            $"Mouse-down at ({actualX}, {actualY}), expected ({x}, {y}): {delivery}");
    }

    public static async Task<JsonElement> StableBoundsAsync(Func<Task<JsonElement>> getBounds)
    {
        JsonElement previous = default;
        for (var i = 0; i < 30; i++)
        {
            var current = await getBounds();
            if (current.TryGetProperty("success", out var success) && success.GetBoolean() && previous.ValueKind == JsonValueKind.Object && current.GetRawText() == previous.GetRawText()) return current;
            previous = current;
            await Task.Delay(250);
        }
        throw new InvalidOperationException("Bounds did not stabilize: " + previous);
    }

    public static async Task AssertSelectionAsync(Func<Task<JsonElement>> getGeometry, string label)
    {
        JsonElement previous = default;
        for (var i = 0; i < 60; i++)
        {
            var current = await getGeometry();
            if (current.GetProperty("available").GetBoolean() && current.GetProperty("selection").GetProperty("width").GetDouble() > 0 && previous.ValueKind == JsonValueKind.Object && current.GetRawText() == previous.GetRawText())
            {
                WinUIDesignerIde.AssertSurfaceGeometryConsistent(current, label);
                return;
            }
            previous = current;
            await Task.Delay(250);
        }
        throw new InvalidOperationException(label + " geometry did not stabilize: " + previous);
    }
}
