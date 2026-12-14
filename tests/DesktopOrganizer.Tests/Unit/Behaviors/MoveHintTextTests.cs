using DesktopOrganizer.Tests.Helpers;
using DesktopOrganizer.UI.Behaviors;

namespace DesktopOrganizer.Tests.Unit.Behaviors;

/// <summary>
/// <see cref="MoveHintText.Compose"/> names the folder the moved file lives in.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public class MoveHintTextTests
{
    private const string Folder = @"C:\Users\someone\DesktopOrganizer\PanelItems";

    /// <summary>Verifies the folder is substituted into the English text.</summary>
    [Fact]
    public void Compose_English_NamesFolder()
    {
        var text = MoveHintText.Compose(TestLocalization.English, Folder);

        Assert.Equal($"The file was moved into the panel and is kept in {Folder}.", text);
    }

    /// <summary>Verifies the Russian wording.</summary>
    [Fact]
    public void Compose_Russian_NamesFolder()
    {
        var text = MoveHintText.Compose(TestLocalization.Russian, Folder);

        Assert.Equal($"Файл перемещён в панель и хранится в папке {Folder}.", text);
    }

    /// <summary>Verifies a missing localization is rejected.</summary>
    [Fact]
    public void Compose_NullLocalization_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => MoveHintText.Compose(null!, Folder));
    }
}
