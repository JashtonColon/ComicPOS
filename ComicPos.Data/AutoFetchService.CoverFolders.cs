namespace ComicPos.Data;

// Cover folders by publisher (2026-12-04: "it's just a big folder with
// everything"). New series already go to Series\<Publisher>\ (see
// DistributorArchive.SeriesFolder); this moves the old ones there.
public partial class AutoFetchService
{
    // Moves each old Series\<Name> [Id] folder into its publisher's folder, then
    // re-points the covers. Safe to run again: it only moves what is still at the
    // top level, and an interrupted run is finished by the re-point pass, which
    // fixes any cover still naming a top-level folder that has since moved.
    public int FileSeriesFoldersByPublisher(CancellationToken cancel)
    {
        var root = Path.Combine(Archive.Root, "Series");
        if (!Directory.Exists(root)) return 0;
        var publisherOf = _db.Issues.Where(i => i.Publisher != "")
            .GroupBy(i => new { i.SeriesId, i.Publisher }).Select(g => new { g.Key.SeriesId, g.Key.Publisher, N = g.Count() })
            .AsEnumerable()
            .GroupBy(x => x.SeriesId).ToDictionary(g => g.Key, g => g.MaxBy(x => x.N)!.Publisher);

        var moved = 0;
        foreach (var dir in Directory.GetDirectories(root))
        {
            if (cancel.IsCancellationRequested) break;
            var m = DistributorArchive.SeriesFolderId.Match(Path.GetFileName(dir));
            if (!m.Success) continue; // a publisher folder already
            // A publisher folder named like a series ("Amp Comics [2025]", before
            // PublisherFolderName dropped the bracket): series folders inside give it away.
            if (Directory.GetDirectories(dir).Any(d => DistributorArchive.SeriesFolderId.IsMatch(Path.GetFileName(d))))
            {
                var pub = Path.Combine(root, DistributorArchive.PublisherFolderName(Path.GetFileName(dir)));
                Directory.CreateDirectory(pub);
                foreach (var child in Directory.GetDirectories(dir))
                {
                    var to = Path.Combine(pub, Path.GetFileName(child));
                    if (Directory.Exists(to)) continue; // left where it is; still readable
                    try { Directory.Move(child, to); moved++; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                try { if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir); } catch (IOException) { }
                continue;
            }
            var home = Path.Combine(root, DistributorArchive.PublisherFolderName(publisherOf.GetValueOrDefault(int.Parse(m.Groups[1].Value))));
            Directory.CreateDirectory(home);
            var dest = Path.Combine(home, Path.GetFileName(dir));
            if (Directory.Exists(dest)) continue; // shortcut: a same-named folder is already there; left as is, both stay readable
            try { Directory.Move(dir, dest); moved++; }
            catch (IOException) { /* a file in use: moved on the next run */ }
            catch (UnauthorizedAccessException) { }
        }
        RepointSeriesFolders(root);
        return moved;
    }

    private void RepointSeriesFolders(string root)
    {
        // Id -> "<Publisher>\<Name> [Id]", for every series folder now inside a publisher folder.
        var now = new Dictionary<int, string>();
        foreach (var pub in Directory.GetDirectories(root).Where(d => !DistributorArchive.SeriesFolderId.IsMatch(d)))
            foreach (var dir in Directory.GetDirectories(pub))
                if (DistributorArchive.SeriesFolderId.Match(Path.GetFileName(dir)) is { Success: true } m)
                    now.TryAdd(int.Parse(m.Groups[1].Value), Path.Combine(Path.GetFileName(pub), Path.GetFileName(dir)));

        var absPrefix = root + Path.DirectorySeparatorChar;               // thumbnails are stored as full paths
        var relPrefix = "Series" + Path.DirectorySeparatorChar;            // hi-res copies relative to the archive
        string? Fix(string? path, string prefix)
        {
            if (path == null || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return path;
            var rest = path[prefix.Length..];
            var top = rest.Split(Path.DirectorySeparatorChar)[0];
            return DistributorArchive.SeriesFolderId.Match(top) is { Success: true } m && now.TryGetValue(int.Parse(m.Groups[1].Value), out var moved)
                ? prefix + moved + rest[top.Length..]
                : path;
        }

        var covers = _db.Covers.Where(c => (c.CoverImagePath != null && c.CoverImagePath.StartsWith(absPrefix))
                                        || (c.HiResImagePath != null && c.HiResImagePath.StartsWith(relPrefix))).ToList();
        foreach (var c in covers)
        {
            c.CoverImagePath = Fix(c.CoverImagePath, absPrefix);
            c.HiResImagePath = Fix(c.HiResImagePath, relPrefix);
        }
        _db.SaveChanges();
    }

    // Pictures in the old flat CoverImages folder that no cover uses (leftover
    // duplicate downloads) go to CoverImages\Not used - never deleted. Only ones
    // older than a day: an import saves there first and files them right after.
    private int SetAsideUnusedFlatCovers()
    {
        var folder = Path.Combine(DistributorArchive.DataFolder, "CoverImages");
        if (!Directory.Exists(folder)) return 0;
        var used = _db.Covers.Where(c => c.CoverImagePath != null).Select(c => c.CoverImagePath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unused = Path.Combine(folder, "Not used");
        var count = 0;
        foreach (var f in Directory.GetFiles(folder))
        {
            if (used.Contains(f) || File.GetLastWriteTime(f) > DateTime.Now.AddDays(-1)) continue;
            Directory.CreateDirectory(unused);
            try { File.Move(f, Path.Combine(unused, Path.GetFileName(f)), overwrite: true); count++; }
            catch (IOException) { /* in use: next time */ }
        }
        return count;
    }
}
