namespace ComicPos.Core.Models;

// One archived distributor file (a Lunar weekly release/FOC XLSX or a PRH
// monthly catalog XLSX), kept forever so any record can be traced back to
// the exact file and row it came from. Identity is the content checksum: the
// same period re-downloaded with identical bytes is the same SourceFile
// (nothing downloaded or re-imported twice); different bytes for the same
// period are a NEW row, and the older version stays on disk and in the table.
public class SourceFile
{
    public int Id { get; set; }

    // "Lunar" or "PRH" - see DistributorArchive.Lunar/Prh.
    public string Distributor { get; set; } = string.Empty;

    // Lunar: "release" or "foc". PRH: "catalog".
    public string Kind { get; set; } = string.Empty;

    // What period the file covers: Lunar "2026-12-02" (a week), PRH "2026-12" (a catalog month).
    public string Period { get; set; } = string.Empty;

    // Path relative to the archive root (DistributorArchive.Root), so moving
    // the archive folder only means changing one setting.
    public string RelativePath { get; set; } = string.Empty;

    // Original file name the distributor served it as (or the legacy
    // SourceFiles name for files registered from before the archive existed).
    public string OriginalName { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string? SourceUrl { get; set; }
    public DateTime DownloadedAt { get; set; }

    // Set once an import of this exact file saved successfully.
    public DateTime? ImportedAt { get; set; }
    public int? RowCount { get; set; }
    public string? ImportError { get; set; }
}
