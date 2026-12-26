namespace TraeTools.Services;

/// <summary>
/// 删除可能包含 junction / 符号链接的目录树。
/// 先删除链接本身（不进入目标），再递归删除普通内容，避免误伤共享目标或被系统拒绝访问。
/// 切换档案里 <c>ModularData\ai-agent</c> 就是指向共享聊天目录的联接。
/// </summary>
public static class SafeFileSystem
{
    public static void DeleteDirectoryTree(string path)
    {
        if (!Directory.Exists(path)) return;

        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                // 只删链接这一项，绝不递归进入它指向的共享目录。
                if ((attributes & FileAttributes.Directory) != 0) Directory.Delete(entry, recursive: false);
                else File.Delete(entry);
            }
            else if ((attributes & FileAttributes.Directory) != 0)
            {
                DeleteDirectoryTree(entry);
            }
            else
            {
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(entry, attributes & ~FileAttributes.ReadOnly);
                File.Delete(entry);
            }
        }
        Directory.Delete(path, recursive: false);
    }
}
