using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Services;

namespace DesktopOrganizer.Tests.Fakes;

/// <summary>
/// In-memory <see cref="IPageManager"/> for the system-monitor tests: a page list, a current page, the two page events,
/// and a working <see cref="SetSystemMonitor"/>. Page add/remove/switch raise the same events the real service raises.
/// </summary>
internal sealed class FakePageManager : IPageManager
{
    private readonly List<PageDescriptor> _pages = [new PageDescriptor("default", null)];

    /// <inheritdoc />
    public event Action<string>? PageChanged;

    /// <inheritdoc />
    public event Action? PagesChanged;

    /// <inheritdoc />
    public IReadOnlyList<string> Pages => [.. _pages.Select(p => p.Id)];

    /// <inheritdoc />
    public IReadOnlyList<PageDescriptor> PageDescriptors => _pages.AsReadOnly();

    /// <inheritdoc />
    public string CurrentPage { get; private set; } = "default";

    /// <summary>Adds a page (optionally with a monitor) and raises <see cref="PagesChanged"/>.</summary>
    /// <param name="id">Page id.</param>
    /// <param name="monitor">Its persisted monitor, if any.</param>
    public void Add(string id, SystemMonitorState? monitor = null)
    {
        _pages.Add(new PageDescriptor(id, id, monitor));
        PagesChanged?.Invoke();
    }

    /// <summary>Gives the page a monitor without raising any event (the state as loaded from disk).</summary>
    /// <param name="id">Page id.</param>
    /// <param name="monitor">The monitor state.</param>
    public void Seed(string id, SystemMonitorState? monitor) => SetSystemMonitor(id, monitor);

    /// <inheritdoc />
    public void SwitchTo(string pageId)
    {
        CurrentPage = pageId;
        PageChanged?.Invoke(pageId);
    }

    /// <inheritdoc />
    public void AddPage(string pageId) => Add(pageId);

    /// <inheritdoc />
    public string AddNewPage() => throw new NotSupportedException();

    /// <inheritdoc />
    public bool RemovePage(string pageId)
    {
        _pages.RemoveAll(p => p.Id == pageId);
        if (CurrentPage == pageId)
        {
            SwitchTo("default");
        }

        PagesChanged?.Invoke();
        return true;
    }

    /// <inheritdoc />
    public string? GetPageName(string pageId) => _pages.FirstOrDefault(p => p.Id == pageId)?.Name;

    /// <inheritdoc />
    public PageRenameResult ValidatePageName(string pageId, string? newName) => throw new NotSupportedException();

    /// <inheritdoc />
    public PageRenameResult RenamePage(string pageId, string? newName) => throw new NotSupportedException();

    /// <inheritdoc />
    public bool SetSystemMonitor(string pageId, SystemMonitorState? state)
    {
        var index = _pages.FindIndex(p => p.Id == pageId);
        if (index < 0 || Equals(_pages[index].SystemMonitor, state))
        {
            return false;
        }

        _pages[index] = _pages[index] with { SystemMonitor = state };
        return true;
    }

    /// <inheritdoc />
    public void Save()
    {
    }
}
