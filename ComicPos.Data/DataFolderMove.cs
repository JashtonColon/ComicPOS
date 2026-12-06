using ComicPos.Core;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// Covers store their picture as a FULL path (C:\Users\<name>\AppData\Local\
// ComicPos\...). Copy the data folder to another PC - a new register, or a
// restore after a dead hard drive - and every path points at a folder that
// isn't there: no pictures, and Repair would download all of them again.
// On startup, if the saved paths are under some other folder but the same
// files are in this PC's data folder, re-point them here once.
public static class DataFolderMove
{
    public static int RebaseCoverPaths(ComicDbContext db)
    {
        var root = ComicPosPaths.DataFolder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var oldRoot = FindOldRoot(db.Covers.Where(c => c.CoverImagePath != null && c.CoverImagePath != "")
            .Select(c => c.CoverImagePath!).Take(200).ToList(), root);
        if (oldRoot == null) return 0;

        var n = oldRoot.Length;
        var moved = db.Covers.Where(c => c.CoverImagePath!.StartsWith(oldRoot))
            .ExecuteUpdate(s => s.SetProperty(c => c.CoverImagePath, c => root + c.CoverImagePath!.Substring(n)));
        db.Covers.Where(c => c.HiResImagePath!.StartsWith(oldRoot))
            .ExecuteUpdate(s => s.SetProperty(c => c.HiResImagePath, c => root + c.HiResImagePath!.Substring(n)));
        CatalogCache.Invalidate(); // ExecuteUpdate skips SaveChanges, which normally does this
        return moved;
    }

    // Figure pictures are saved with full paths too (FigureService.SaveImage).
    public static int RebaseFigurePaths(ComicDbContext db)
    {
        var root = ComicPosPaths.DataFolder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var oldRoot = FindOldRoot(db.Figures.Where(f => f.ImagePath != null && f.ImagePath != "")
            .Select(f => f.ImagePath!).Take(200).ToList(), root);
        if (oldRoot == null) return 0;
        var n = oldRoot.Length;
        return db.Figures.Where(f => f.ImagePath!.StartsWith(oldRoot))
            .ExecuteUpdate(s => s.SetProperty(f => f.ImagePath, f => root + f.ImagePath!.Substring(n)));
    }

    // The folder the paths were saved under: cut each path at the point where
    // the rest of it exists under this PC's data folder. Null when the paths
    // already point here, or the files were not copied over (nothing to fix).
    internal static string? FindOldRoot(IEnumerable<string> paths, string root)
    {
        foreach (var path in paths)
        {
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || File.Exists(path)) continue;
            var parts = path.Split('\\', '/');
            for (var i = 1; i < parts.Length; i++)
                if (File.Exists(Path.Combine(root, Path.Combine(parts[i..]))))
                    return path[..(parts[..i].Sum(p => p.Length) + i)]; // up to and including the separator
        }
        return null;
    }
}
