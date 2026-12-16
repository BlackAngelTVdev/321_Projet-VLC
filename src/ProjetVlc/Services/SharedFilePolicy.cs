namespace ProjetVlc.Services;

// Confines served files to the shared folders (US6, criterion F4). A peer
// requests a catalog id, never a path, but the resolved path is still checked
// so a bad entry cannot leak a file outside the shared roots.
public static class SharedFilePolicy
{
    // Resolves a relative path inside one of the shared roots. Traversal
    // (".."), rooted paths, drive paths and symbolic links are refused.
    public static bool TryResolve(IEnumerable<string> roots, string relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath)) return false;

        var raw = relativePath.Trim();
        if (raw.IndexOf('\0') >= 0) return false;
        if (Path.IsPathRooted(raw) || raw.StartsWith('/') || raw.StartsWith('\\')) return false;
        if (raw.Length >= 2 && raw[1] == ':') return false;

        var parts = raw.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        foreach (var part in parts)
        {
            if (part is "." or "..") return false;
        }

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string rootFull;
            try { rootFull = Path.GetFullPath(root); } catch (Exception) { continue; }
            if (!Directory.Exists(rootFull)) continue;

            string candidate;
            try { candidate = Path.GetFullPath(Path.Combine([rootFull, .. parts])); } catch (Exception) { continue; }
            if (!IsUnder(rootFull, candidate)) continue;
            if (ContainsSymlink(rootFull, candidate)) continue;
            if (!File.Exists(candidate)) continue;

            fullPath = candidate;
            return true;
        }

        return false;
    }

    // Same check for a path already stored in the catalog: it must stay under
    // a shared root and contain no symbolic link below that root.
    public static bool IsAllowed(IEnumerable<string> roots, string filePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath)) return false;

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string rootFull;
            try { rootFull = Path.GetFullPath(root); } catch (Exception) { continue; }
            if (!Directory.Exists(rootFull)) continue;

            string candidate;
            try { candidate = Path.GetFullPath(filePath); } catch (Exception) { continue; }
            if (!IsUnder(rootFull, candidate)) continue;
            if (ContainsSymlink(rootFull, candidate)) continue;
            if (!File.Exists(candidate)) continue;

            fullPath = candidate;
            return true;
        }

        return false;
    }

    private static bool IsUnder(string root, string candidate)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.Ordinal);
    }

    // Checks every component below the root: the root itself may be a folder
    // chosen by the user (which can be a link), not what it contains.
    private static bool ContainsSymlink(string rootFull, string candidate)
    {
        var relative = Path.GetRelativePath(rootFull, candidate);
        var current = rootFull;

        foreach (var part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current)
                ? new DirectoryInfo(current)
                : new FileInfo(current);

            if (info.LinkTarget is not null) return true;
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
        }

        return false;
    }
}
