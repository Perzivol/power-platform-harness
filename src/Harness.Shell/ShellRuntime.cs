namespace Harness.Shell;

public static class ShellRuntime
{
    /// <summary>Give each harness its own taskbar identity (grouping, pinning).</summary>
    public static void SetAppUserModelId(string id) => Native.SetAppUserModelId(id);
}
