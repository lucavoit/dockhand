using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>A bright colour and the key's number: shows that a key lights up, where it is and which way is up.</summary>
public static class TestPattern
{
    private static readonly string[] Colors = ["#ef4444", "#f59e0b", "#34d399", "#38bdf8", "#a78bfa", "#f472b6"];

    public static void Draw(KeyCanvas canvas, int key)
    {
        canvas.Clear(Colors[key % Colors.Length]);
        canvas.Text((key + 1).ToString(), KeyCanvas.Center, 92, 72, SKColors.White, FontWeight.Bold);
        canvas.Text("▲ top", KeyCanvas.Center, 26, 18, SKColors.White, FontWeight.SemiBold); // shows if rotation is right
    }
}
