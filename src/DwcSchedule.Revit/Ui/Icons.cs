using System.Resources;
using System.Windows.Media.Imaging;

namespace DwcSchedule.Revit.Ui;

/// <summary>The ribbon icons, read straight from the assembly so no pack:// URI has to be registered.</summary>
public static class Icons
{
    public static BitmapSource Get(int size)
    {
        var resources = new ResourceManager($"{typeof(Icons).Assembly.GetName().Name}.g", typeof(Icons).Assembly);
        using var stream = resources.GetStream($"resources/icon{size}.png")
                           ?? throw new InvalidOperationException($"Icon {size} is not in the assembly.");
        return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }
}
