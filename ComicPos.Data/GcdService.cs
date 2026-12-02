using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ComicPos.Core.Models;
using ComicPos.Core.Services;

namespace ComicPos.Data;

public class GcdService : IGcdService
{
    private const string BaseUrl = "https://www.comics.org/api";

    // Pagination/call-budget guards - GCD rate-limits anonymous access
    // (the docs don't say by how much), and resolving a publisher name
    // costs two extra calls per distinct series (issue -> series ->
    // publisher). Capping how many pages/series we touch keeps one run
    // from hammering a free, unauthenticated API too hard.
    private const int MaxPages = 5;
    private const int MaxSeriesToResolve = 150;
    private static readonly TimeSpan RequestDelay = TimeSpan.FromMilliseconds(400);

    private static readonly HttpClient Http = BuildClient();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    // Publisher names rarely change - caching across the process's
    // lifetime avoids re-resolving the same series/publisher on every
    // weekly check.
    private static readonly Dictionary<string, string> SeriesPublisherUrlCache = new();
    private static readonly Dictionary<string, string> PublisherNameCache = new();

    private static HttpClient BuildClient()
    {
        var client = new HttpClient();
        client.Timeout = TimeSpan.FromSeconds(45);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ComicPos/1.0 (personal single-store inventory tool)");
        // comics.org's API is Django REST Framework, which by default
        // renders its "browsable API" - an actual HTML page, not JSON -
        // unless the request explicitly asks for JSON. Without this
        // header every call here silently got HTML back instead of data
        // (surfaced as a JSON parse error starting with '<').
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    // See IGcdService - deliberately does NOT swallow its own failures.
    public ComicListWeek GetThisWeeksOnSaleIssues()
    {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var year = ISOWeek.GetYear(today.ToDateTime(TimeOnly.MinValue));
            var week = ISOWeek.GetWeekOfYear(today.ToDateTime(TimeOnly.MinValue));

            var issues = FetchOnSaleIssues(year, week);
            if (issues.Count == 0)
                throw new InvalidOperationException($"on_sale_weekly returned 0 issues for ISO week {week}/{year}");

            var distinctSeriesUrls = issues.Select(i => i.series).Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct().Take(MaxSeriesToResolve).ToList();
            foreach (var seriesUrl in distinctSeriesUrls)
                ResolvePublisherName(seriesUrl!);

            var entries = new List<ComicListEntry>();
            foreach (var issue in issues)
            {
                if (issue.variant_of != null) continue; // one row per base issue, not per cover variant
                if (issue.price != null && !issue.price.Contains("USD", StringComparison.OrdinalIgnoreCase)) continue;

                var seriesName = Regex.Replace(issue.series_name ?? "", @"\s*\(\d{4}(?:-\d{4})?\s+series\)\s*$", "", RegexOptions.IgnoreCase).Trim();
                if (seriesName.Length == 0) continue;

                var numberMatch = Regex.Match(issue.descriptor ?? "", @"^\s*(\d+(?:\.\d+)?)");
                if (!numberMatch.Success) continue; // no plain issue number (TPs, omnibuses, etc.) - skip rather than guess

                decimal? price = null;
                if (issue.price != null)
                {
                    var priceMatch = Regex.Match(issue.price, @"(\d+(?:\.\d+)?)");
                    if (priceMatch.Success) price = decimal.Parse(priceMatch.Value, CultureInfo.InvariantCulture);
                }

                var publisher = "";
                if (issue.series != null &&
                    SeriesPublisherUrlCache.TryGetValue(issue.series, out var pubUrl) &&
                    PublisherNameCache.TryGetValue(pubUrl, out var resolvedName))
                {
                    publisher = resolvedName;
                }

                entries.Add(new ComicListEntry
                {
                    Publisher = publisher,
                    RawTitle = $"{seriesName} #{issue.descriptor}",
                    SeriesName = seriesName,
                    IssueNumber = float.Parse(numberMatch.Groups[1].Value, CultureInfo.InvariantCulture),
                    CoverLetter = "A",
                    Price = price
                });
            }

            if (entries.Count == 0)
                throw new InvalidOperationException($"fetched {issues.Count} issues from on_sale_weekly but none had a plain issue number to parse");

            // GCD only gives a month, not an exact day - estimate the
            // Wednesday of the requested ISO week as the ship date (every
            // major US publisher ships new comics on Wednesday).
            var releaseDate = ISOWeek.ToDateTime(year, week, DayOfWeek.Wednesday);

            return new ComicListWeek { ReleaseDate = DateOnly.FromDateTime(releaseDate), Entries = entries };
    }

    // See IGcdService for the full contract. Two-step lookup because
    // GCD's list endpoints return a slimmer shape than the per-issue
    // detail endpoint - confirmed live: a /series/name/.../issue/N/
    // result has no "cover" field at all, only its own api_url, which has
    // to be fetched separately to get the actual cover scan URL. Every
    // exit point returns a Reason, success or failure, so a run that
    // backfills nothing says exactly why instead of just "0."
    public GcdCoverLookupResult FindAndDownloadCover(string seriesName, float issueNumber, DateOnly? expectedDate, string fileNameHint, int maxCoversNeeded = 1)
    {
        var numberText = issueNumber == Math.Floor(issueNumber)
            ? ((int)issueNumber).ToString(CultureInfo.InvariantCulture)
            : issueNumber.ToString(CultureInfo.InvariantCulture);

        // Path-segment API (no query-string filters - confirmed live
        // against comics.org, see GrandComicsDatabase/gcd-django wiki).
        // Escape each segment separately: Uri.EscapeDataString would also
        // escape a literal "/" in a series name (GCD issue #671 notes
        // that breaks the match), and there shouldn't be one in an issue
        // number anyway.
        //
        // No "/year/{Y}/" segment anymore (there used to be one, built
        // from expectedDate.Year) - that segment matches the SERIES'
        // start year, not this issue's own release date, and we have no
        // reliable value for the former. Confirmed live: a genuinely
        // current Wonder Woman issue, with its own correct release year
        // passed here, still matched nothing every time, because the
        // series itself started years before that. Broadening the
        // request and picking the closest match by publication_date
        // client-side (below) avoids needing that value at all.
        var encodedName = Uri.EscapeDataString(seriesName);
        var url = $"{BaseUrl}/series/name/{encodedName}/issue/{numberText}/";

        string listJson;
        try
        {
            Thread.Sleep(RequestDelay);
            listJson = Http.GetStringAsync(url).GetAwaiter().GetResult();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return RateLimited($"{ex.Message} ({url})");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
        {
            return Blocked($"{ex.Message} ({url})");
        }
        catch (Exception ex)
        {
            return Fail($"GCD request failed: {ex.GetType().Name}", $"{ex.Message} ({url})");
        }

        GcdIssueListResponse? list;
        try
        {
            list = JsonSerializer.Deserialize<GcdIssueListResponse>(listJson, JsonOptions);
        }
        catch (Exception ex)
        {
            return Fail("GCD returned unparseable data", $"{ex.Message} - response started with \"{Truncate(listJson, 80)}\"");
        }

        var matches = list?.results;
        if (matches == null || matches.Count == 0)
            return Fail("no match in GCD for this series/issue/year", $"{seriesName} #{numberText}" + (expectedDate != null ? $" ({expectedDate:yyyy-MM-dd})" : " (no date given)"));

        // More than one same-named series can share this exact issue
        // number (a character relaunched across decades can publish the
        // same number more than once) - whichever result's own
        // publication_date sits closest to expectedDate is almost always
        // the right one. GCD only gives month-level precision here
        // ("YYYY-MM" or "YYYY-MM-DD" - handled either way by
        // ParseApproximateDate below), which is still specific enough to
        // tell decades apart. Ties/unparseable dates fall back to
        // preferring the base (non-variant) printing, the old rule. Kept
        // as a full ordering (not just the single best) now, so more than
        // one cover can be pulled from the candidates GCD already
        // returned in this one list call when maxCoversNeeded calls for
        // it - variant_of being non-null is the only signal GCD's list
        // shape gives for "this is a variant printing," so that's all
        // AssignCoversByLetter (AutoFetchService) has to go on for these.
        var ordered = expectedDate != null
            ? matches
                .OrderBy(m => ParseApproximateDate(m.publication_date) is { } d
                    ? Math.Abs(d.DayNumber - expectedDate.Value.DayNumber)
                    : int.MaxValue)
                .ThenBy(m => string.IsNullOrWhiteSpace(m.variant_of) ? 0 : 1)
                .ToList()
            : matches.OrderBy(m => string.IsNullOrWhiteSpace(m.variant_of) ? 0 : 1).ToList();

        var allCovers = new List<CoverCandidate>();
        var i = 0;
        string? lastReason = null;
        string? lastDetail = null;
        foreach (var candidate in ordered.Take(Math.Max(1, maxCoversNeeded)))
        {
            var hint = i == 0 ? fileNameHint : $"{fileNameHint}_{i}";
            var (path, reason, detail, rateLimited) = FetchAndDownloadOneCover(candidate, hint);
            i++;
            if (rateLimited)
            {
                if (allCovers.Count == 0) return RateLimited(detail ?? reason ?? "429/403 fetching cover");
                break; // keep whatever already downloaded - don't ask GCD for more right now
            }
            if (path != null)
                allCovers.Add(new CoverCandidate { Label = string.IsNullOrWhiteSpace(candidate.variant_of) ? null : "Variant", ImagePath = path });
            else
            {
                lastReason = reason;
                lastDetail = detail;
            }
        }

        if (allCovers.Count == 0)
            return Fail(lastReason ?? "GCD matched the issue but gave no usable cover", lastDetail);

        return new GcdCoverLookupResult { ImagePath = allCovers[0].ImagePath, Reason = "found via GCD", AllCovers = allCovers };
    }

    // One candidate's own two-step lookup (detail call for its real cover
    // scan URL, then the image download itself) - pulled out of
    // FindAndDownloadCover so the same logic runs once per candidate
    // whether only one cover is needed or several are.
    private static (string? Path, string? Reason, string? Detail, bool RateLimited) FetchAndDownloadOneCover(GcdIssueDto candidate, string fileNameHint)
    {
        if (string.IsNullOrWhiteSpace(candidate.api_url))
            return (null, "GCD matched the issue but gave no detail link to follow", null, false);

        string issueJson;
        try
        {
            Thread.Sleep(RequestDelay);
            issueJson = Http.GetStringAsync(candidate.api_url).GetAwaiter().GetResult();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return (null, "GCD rate limit hit (429) - stop using it for the rest of this run", $"{ex.Message} ({candidate.api_url})", true);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
        {
            return (null, "GCD blocked this app (403, likely Cloudflare) - reports say this can take 24+ hours to clear, not just a short wait", $"{ex.Message} ({candidate.api_url})", true);
        }
        catch (Exception ex)
        {
            return (null, $"GCD detail request failed: {ex.GetType().Name}", $"{ex.Message} ({candidate.api_url})", false);
        }

        GcdIssueDetailDto? detail;
        try
        {
            detail = JsonSerializer.Deserialize<GcdIssueDetailDto>(issueJson, JsonOptions);
        }
        catch (Exception ex)
        {
            return (null, "GCD detail returned unparseable data", $"{ex.Message} - response started with \"{Truncate(issueJson, 80)}\"", false);
        }

        if (string.IsNullOrWhiteSpace(detail?.cover))
            return (null, "GCD has this issue on file but no cover scan uploaded for it", candidate.api_url, false);

        byte[] bytes;
        try
        {
            Thread.Sleep(RequestDelay);
            bytes = Http.GetByteArrayAsync(detail.cover).GetAwaiter().GetResult();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return (null, "GCD rate limit hit (429) - stop using it for the rest of this run", $"{ex.Message} ({detail.cover})", true);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
        {
            return (null, "GCD blocked this app (403, likely Cloudflare) - reports say this can take 24+ hours to clear, not just a short wait", $"{ex.Message} ({detail.cover})", true);
        }
        catch (Exception ex)
        {
            return (null, $"GCD cover image download failed: {ex.GetType().Name}", $"{ex.Message} ({detail.cover})", false);
        }

        try
        {
            var folder = Path.Combine(ComicPos.Core.ComicPosPaths.DataFolder, "CoverImages");
            Directory.CreateDirectory(folder);

            var ext = Path.GetExtension(new Uri(detail.cover).LocalPath);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";

            var invalid = Path.GetInvalidFileNameChars();
            var safeName = new string(fileNameHint.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
            var path = Path.Combine(folder, $"{safeName}{ext}");

            File.WriteAllBytes(path, bytes);
            return (path, null, null, false);
        }
        catch (Exception ex)
        {
            return (null, $"couldn't save the downloaded cover: {ex.GetType().Name}", ex.Message, false);
        }
    }

    private static GcdCoverLookupResult Fail(string reason, string? detail) =>
        new GcdCoverLookupResult { ImagePath = null, Reason = reason, Detail = detail };

    private static GcdCoverLookupResult RateLimited(string detail) =>
        new GcdCoverLookupResult { ImagePath = null, Reason = "GCD rate limit hit (429) - stop using it for the rest of this run", Detail = detail, IsRateLimited = true };

    // GCD's image CDN (files1.comics.org) is separately protected by
    // Cloudflare, and a confirmed report on GCD's own mailing list says
    // that block can persist for 24+ hours once tripped - a different
    // (and worse) situation than the API's own 429, which just needs to
    // wait out an hourly window. Treated the same as a rate limit (stop
    // calling GCD for the rest of this run) so a persistent 403 doesn't
    // turn into hundreds of further blocked requests that could extend
    // the block further.
    private static GcdCoverLookupResult Blocked(string detail) =>
        new GcdCoverLookupResult { ImagePath = null, Reason = "GCD blocked this app (403, likely Cloudflare) - reports say this can take 24+ hours to clear, not just a short wait", Detail = detail, IsRateLimited = true };

    private static string Truncate(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= max ? s : s.Substring(0, max) + "...";
    }

    // GCD's publication_date is free-text-ish but usually "YYYY-MM-DD" or
    // just "YYYY-MM" (no day) - handled defensively since there's no
    // schema guarantee, only observed examples. Returns null (never
    // throws) for anything that doesn't parse, so a weird value just
    // loses its tie-break vote instead of blowing up the whole lookup.
    private static DateOnly? ParseApproximateDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (DateOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact)) return exact;

        var parts = raw.Split('-');
        if (parts.Length >= 2 && int.TryParse(parts[0], out var y) && int.TryParse(parts[1], out var mo) && mo is >= 1 and <= 12)
        {
            try { return new DateOnly(y, mo, 1); } catch { return null; }
        }
        return null;
    }

    // See IGcdService.FindRunIssuesByBarcode.
    private static readonly TimeSpan GapFillDelay = TimeSpan.FromSeconds(4);

    public List<GcdRunIssue> FindRunIssuesByBarcode(string seriesName, float knownIssueNumber, string knownUpcBase,
        IReadOnlyCollection<float> wanted, Action<string>? onProgress = null)
    {
        static string Digits(string? s) => new((s ?? "").Where(char.IsAsciiDigit).ToArray());

        // 1. Which GCD series is our run? Check base copies of the known issue, newest series first.
        var candidates = new List<GcdIssueDto>();
        string? url = $"{BaseUrl}/series/name/{Uri.EscapeDataString(seriesName)}/issue/{knownIssueNumber.ToString("0.##", CultureInfo.InvariantCulture)}/";
        for (var page = 0; url != null && page < 10; page++)
        {
            var list = GetJson<GcdIssueListResponse>(url);
            candidates.AddRange(list?.results?.Where(r => r.variant_of == null && r.api_url != null) ?? Enumerable.Empty<GcdIssueDto>());
            url = list?.next;
        }
        static int SeriesYear(GcdIssueDto d) => int.TryParse(Regex.Match(d.series_name ?? "", @"\((\d{4})").Groups[1].Value, out var y) ? y : 0;
        string? seriesUrl = null, gcdName = null;
        foreach (var c in candidates.OrderByDescending(SeriesYear).Take(12))
        {
            onProgress?.Invoke($"GCD: checking {c.series_name} #{c.descriptor} barcode...");
            var detail = GetJson<GcdIssueDetailDto>(c.api_url!);
            if (Digits(detail?.barcode).StartsWith(knownUpcBase, StringComparison.Ordinal))
            {
                seriesUrl = c.series; gcdName = c.series_name;
                break;
            }
        }
        // 1b. GCD files some runs with dual numbering ("23 (987)" - The Amazing
        // Spider-Man 2025), which its issue-number lookup above never returns.
        // Fall back to its series-name search and check the same known issue's
        // barcode in each candidate run's own descriptor list, newest first.
        var runsChecked = 0;
        if (seriesUrl == null)
        {
            var runs = new List<GcdSeriesListItem>();
            string? listUrl = $"{BaseUrl}/series/name/{Uri.EscapeDataString(seriesName)}/";
            for (var page = 0; listUrl != null && page < 10; page++)
            {
                var list = GetJson<GcdSeriesListResponse>(listUrl);
                runs.AddRange(list?.results ?? new List<GcdSeriesListItem>());
                listUrl = list?.next;
            }
            foreach (var run in runs.Where(r => r.api_url != null).OrderByDescending(r => r.year_began ?? 0).Take(12))
            {
                var descs = run.issue_descriptors ?? new List<string>();
                var issues = run.active_issues ?? new List<string>();
                var idx = descs.FindIndex(d => !d.Contains('[') && LeadingNumber(d) == knownIssueNumber);
                if (idx < 0 || idx >= issues.Count) continue;
                runsChecked++;
                onProgress?.Invoke($"GCD: checking {run.name} ({run.year_began}) #{descs[idx]} barcode...");
                var detail = GetJson<GcdIssueDetailDto>(issues[idx]);
                if (Digits(detail?.barcode).StartsWith(knownUpcBase, StringComparison.Ordinal))
                {
                    seriesUrl = run.api_url; gcdName = $"{run.name} ({run.year_began})";
                    break;
                }
            }
        }
        if (seriesUrl == null)
            throw new InvalidOperationException($"none of GCD's {candidates.Count} \"{seriesName}\" #{knownIssueNumber:0.##} entries (or {runsChecked} run(s) found by series name) has a barcode starting {knownUpcBase} - can't tell which GCD series is this run");

        // 2. Read only the wanted issue numbers from that series.
        var series = GetJson<GcdSeriesDetailDto>(seriesUrl)
            ?? throw new InvalidOperationException($"couldn't read GCD series {seriesUrl}");
        var found = new List<GcdRunIssue>();
        var want = wanted.ToHashSet();
        for (var i = 0; i < Math.Min(series.issue_descriptors?.Count ?? 0, series.active_issues?.Count ?? 0); i++)
        {
            var desc = series.issue_descriptors![i];
            if (desc.Contains('[') || LeadingNumber(desc) is not float n || !want.Remove(n)) continue;
            onProgress?.Invoke($"GCD: reading {gcdName} #{desc}...");
            var d = GetJson<GcdIssueDetailDto>(series.active_issues![i]);
            if (d == null) continue;
            var price = Regex.Match(d.price ?? "", @"(\d+(?:\.\d+)?)\s*USD");
            found.Add(new GcdRunIssue(n, desc, ParseApproximateDate(d.on_sale_date) ?? ParseApproximateDate(d.key_date),
                Digits(d.barcode) is { Length: > 0 } bc ? bc : null,
                price.Success ? decimal.Parse(price.Groups[1].Value, CultureInfo.InvariantCulture) : null,
                gcdName!));
        }
        return found;
    }

    // See IGcdService.FindSeriesUpcBase. Name match ignores case, a leading
    // "The" and punctuation ("MAGIK" = "Magik", "X-FORCE" = "X-Force").
    public (string Upc12, string GcdName, int YearBegan)? FindSeriesUpcBase(string seriesName, int yearFrom, int yearTo, float issueNumber,
        Action<string>? onProgress = null)
    {
        static string Digits(string? s) => new((s ?? "").Where(char.IsAsciiDigit).ToArray());
        static string Key(string s) => SeriesKey(s);
        var want = Key(seriesName);
        var runs = new List<GcdSeriesListItem>();
        string? listUrl = $"{BaseUrl}/series/name/{Uri.EscapeDataString(seriesName)}/";
        for (var page = 0; listUrl != null && page < 5; page++)
        {
            var list = GetJson<GcdSeriesListResponse>(listUrl);
            runs.AddRange(list?.results ?? new List<GcdSeriesListItem>());
            listUrl = list?.next;
        }
        foreach (var run in runs.Where(r => r.api_url != null && r.name != null && Key(r.name) == want
                     && r.year_began is int y && y >= yearFrom && y <= yearTo)
                     .OrderByDescending(r => r.year_began))
        {
            var descs = run.issue_descriptors ?? new List<string>();
            var issues = run.active_issues ?? new List<string>();
            var idx = descs.FindIndex(d => !d.Contains('[') && LeadingNumber(d) == issueNumber);
            if (idx < 0 || idx >= issues.Count) continue;
            onProgress?.Invoke($"GCD: barcode of {run.name} ({run.year_began}) #{descs[idx]}...");
            var barcode = Digits(GetJson<GcdIssueDetailDto>(issues[idx])?.barcode);
            // A direct-market single is 12-digit UPC + 5-digit add-on; the add-on's
            // first 3 digits must be this issue number or it's someone else's copy.
            if (barcode.Length == 17 && int.Parse(barcode.Substring(12, 3)) == (int)issueNumber)
                return (barcode[..12], run.name!, run.year_began!.Value);
        }
        return null;
    }

    // Series name for matching: no case, leading "The" or punctuation. Shared with GcdDump.
    internal static string SeriesKey(string s) =>
        new(Regex.Replace(s, @"^\s*the\s+", "", RegexOptions.IgnoreCase).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    // "23 (987)" -> 23 (the run's own number, not the legacy one in brackets).
    internal static float? LeadingNumber(string descriptor)
    {
        var m = Regex.Match(descriptor, @"^\s*(\d+(?:\.\d+)?)");
        return m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    // Polite GET for the gap filler: fixed delay, and a 429 waits a minute
    // and retries (3 tries) instead of hammering.
    private static T? GetJson<T>(string url)
    {
        for (var attempt = 1; ; attempt++)
        {
            Thread.Sleep(GapFillDelay);
            HttpResponseMessage resp;
            // GCD is a volunteer site and sometimes answers slowly: a timeout
            // waits 30s and retries (3 tries) instead of ending a long run.
            try { resp = Http.GetAsync(url).GetAwaiter().GetResult(); }
            catch (TaskCanceledException) when (attempt < 3) { Thread.Sleep(TimeSpan.FromSeconds(30)); continue; }
            using var _ = resp;
            if ((int)resp.StatusCode == 429)
            {
                // GCD says how long (Retry-After): ~40 requests an hour, so a block can
                // last most of an hour. Wait out a short one; stop at once on a long
                // one - retrying only spends requests and pushes the block further out.
                var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1);
                if (attempt < 3 && wait <= TimeSpan.FromMinutes(2)) { Thread.Sleep(wait); continue; }
                throw new GcdRateLimitedException($"GCD is rate-limiting (HTTP 429) - available again after {DateTime.Now + wait:HH:mm}");
            }
            // 5xx (GCD's own or its Cloudflare front, e.g. 525) is usually brief.
            if ((int)resp.StatusCode >= 500 && attempt < 3) { Thread.Sleep(TimeSpan.FromSeconds(30)); continue; }
            resp.EnsureSuccessStatusCode();
            return JsonSerializer.Deserialize<T>(resp.Content.ReadAsStringAsync().GetAwaiter().GetResult(), JsonOptions);
        }
    }

    private static List<GcdIssueDto> FetchOnSaleIssues(int year, int week)
    {
        var all = new List<GcdIssueDto>();
        string? url = $"{BaseUrl}/issue/on_sale_weekly/{year}/week/{week}/";

        var pages = 0;
        while (url != null && pages < MaxPages)
        {
            Thread.Sleep(RequestDelay);
            var json = Http.GetStringAsync(url).GetAwaiter().GetResult();
            var page = JsonSerializer.Deserialize<GcdIssueListResponse>(json, JsonOptions);
            if (page?.results == null) break;

            all.AddRange(page.results);
            url = page.next;
            pages++;
        }

        return all;
    }

    private static void ResolvePublisherName(string seriesUrl)
    {
        if (SeriesPublisherUrlCache.ContainsKey(seriesUrl)) return;

        try
        {
            Thread.Sleep(RequestDelay);
            var seriesJson = Http.GetStringAsync(seriesUrl).GetAwaiter().GetResult();
            var series = JsonSerializer.Deserialize<GcdSeriesDto>(seriesJson, JsonOptions);
            if (series?.publisher == null) return;

            SeriesPublisherUrlCache[seriesUrl] = series.publisher;

            if (PublisherNameCache.ContainsKey(series.publisher)) return;

            Thread.Sleep(RequestDelay);
            var pubJson = Http.GetStringAsync(series.publisher).GetAwaiter().GetResult();
            var publisher = JsonSerializer.Deserialize<GcdPublisherDto>(pubJson, JsonOptions);
            if (!string.IsNullOrWhiteSpace(publisher?.name))
                PublisherNameCache[series.publisher] = publisher.name;
        }
        catch
        {
            // Leave this series unresolved - its entries just end up with
            // a blank Publisher, which Tracked Publishers filtering (in
            // AutoFetchService) naturally excludes rather than mishandles.
        }
    }

    private class GcdIssueListResponse
    {
        public int count { get; set; }
        public string? next { get; set; }
        public List<GcdIssueDto>? results { get; set; }
    }

    private class GcdIssueDto
    {
        public string? series_name { get; set; }
        public string? descriptor { get; set; }
        public string? publication_date { get; set; }
        public string? price { get; set; }
        public string? variant_of { get; set; }
        public string? series { get; set; }
        public string? api_url { get; set; }
    }

    // The detail view (by id) returns a richer shape than the list view
    // used above - only the cover scan URL is needed here.
    private class GcdIssueDetailDto
    {
        public string? cover { get; set; }
        public string? barcode { get; set; }
        public string? on_sale_date { get; set; }
        public string? key_date { get; set; }
        public string? price { get; set; }
    }

    private class GcdSeriesDetailDto
    {
        public List<string>? issue_descriptors { get; set; }
        public List<string>? active_issues { get; set; }
    }

    private class GcdSeriesListResponse
    {
        public string? next { get; set; }
        public List<GcdSeriesListItem>? results { get; set; }
    }

    private class GcdSeriesListItem
    {
        public string? api_url { get; set; }
        public string? name { get; set; }
        public int? year_began { get; set; }
        public List<string>? issue_descriptors { get; set; }
        public List<string>? active_issues { get; set; }
    }

    private class GcdSeriesDto
    {
        public string? publisher { get; set; }
    }

    private class GcdPublisherDto
    {
        public string? name { get; set; }
    }
}

// GCD answered 429 with a long Retry-After: stop using it for this run.
public class GcdRateLimitedException(string message) : InvalidOperationException(message);
