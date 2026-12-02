namespace ComicPos.Core;

// The one place the app's data folder is decided (database, settings, cover
// images, backups, distributor archive). Default is %LOCALAPPDATA%\ComicPos,
// exactly as before; setting COMICPOS_DATA_DIR points everything at another
// folder - used to run the services against a COPY of the data for testing,
// so a test can never touch the live database, backups or images.
public static class ComicPosPaths
{
    public static string DataFolder =>
        Environment.GetEnvironmentVariable("COMICPOS_DATA_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ComicPos");
}
