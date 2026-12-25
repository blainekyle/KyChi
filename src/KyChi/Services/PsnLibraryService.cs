using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using KyChi.Models;

namespace KyChi.Services;

public sealed class PsnConnectionStatus
{
    public bool IsConnected { get; init; }
    public DateTimeOffset? LastSyncedAt { get; init; }
    public int CachedGameCount { get; init; }
    public string? LastError { get; init; }
}

public sealed partial class PsnLibraryService
{
    public const string PsnLoginUrl = "https://www.playstation.com/";
    public const string PsnSsoCookieUrl = "https://ca.account.sony.com/api/v1/ssocookie";

    private const string AuthBaseUrl = "https://ca.account.sony.com/api/authz/v3/oauth";
    private const string UserGamesUrl = "https://m.np.playstation.com/api/gamelist/v2/users/me/titles?limit=60&categories=ps4_game,ps5_native_game";
    private const string ClientId = "09515159-7237-4370-9b40-3806e67c0891";
    private const string RedirectUri = "com.scee.psxandroid.scecompcall://redirect";
    private const string BasicAuthSecret = "MDk1MTUxNTktNzIzNy00MzcwLTliNDAtMzgwNmU2N2MwODkxOnVjUGprYTV0bnRCMktxc1A=";
    private const string Scopes = "psn:mobile.v2.core psn:clientapp";

    private static readonly byte[] DpapiEntropy = "KyChi.PsnOAuth.v1"u8.ToArray();

    private readonly string _tokensFilePath;
    private readonly string _gamesCacheFilePath;
    public string GameArtCacheDirectory { get; }
    private readonly HttpClient _apiHttpClient;
    private readonly object _sync = new();

    private List<PsnGameItem> _cachedGames = [];
    private DateTimeOffset? _lastSyncedAt;
    private string? _lastError;

    private sealed class StoredPsnTokens
    {
        public string AccessToken { get; set; } = string.Empty;
        public DateTimeOffset AccessTokenExpiresAt { get; set; }
        public string RefreshToken { get; set; } = string.Empty;
        public DateTimeOffset RefreshTokenExpiresAt { get; set; }
    }

    private sealed class CachedGamesEnvelope
    {
        public DateTimeOffset LastSyncedAt { get; set; }
        public List<PsnGameItem> Games { get; set; } = [];
    }

    public PsnLibraryService(string appDataDirectory, HttpClient? customHttpClient = null)
    {
        Directory.CreateDirectory(appDataDirectory);
        _tokensFilePath = Path.Combine(appDataDirectory, "psn_tokens.bin");
        _gamesCacheFilePath = Path.Combine(appDataDirectory, "psn_games_cache.json");
        GameArtCacheDirectory = Path.Combine(appDataDirectory, "game_art_cache");
        Directory.CreateDirectory(GameArtCacheDirectory);

        _apiHttpClient = customHttpClient ?? CreateDefaultApiClient();
        LoadGamesCacheFromDisk();
    }

    public PsnConnectionStatus GetStatus()
    {
        lock (_sync)
        {
            var tokens = TryLoadTokens();
            var hasValidAuth = tokens is not null && tokens.RefreshTokenExpiresAt > DateTimeOffset.UtcNow;
            return new PsnConnectionStatus
            {
                IsConnected = hasValidAuth,
                LastSyncedAt = _lastSyncedAt,
                CachedGameCount = _cachedGames.Count,
                LastError = _lastError
            };
        }
    }

    public IReadOnlyList<PsnGameItem> GetCachedGames()
    {
        lock (_sync)
        {
            return _cachedGames.ToList();
        }
    }

    /// <summary>
    /// Extracts a 64-character alphanumeric npsso token from either a raw string or {"npsso":"..."} JSON.
    /// </summary>
    public static string ParseNpssoInput(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            throw new ArgumentException("Please paste your 64-character NPSSO token or JSON from Sony's ssocookie page.");
        }

        var trimmed = rawInput.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.TryGetProperty("npsso", out var prop) &&
                    prop.ValueKind == JsonValueKind.String)
                {
                    trimmed = prop.GetString()?.Trim() ?? string.Empty;
                }
            }
            catch
            {
                // Fall back to regex extraction below.
            }
        }

        var match = NpssoTokenRegex().Match(trimmed);
        if (!match.Success)
        {
            throw new ArgumentException("Invalid NPSSO token. Expected a 64-character alphanumeric code from ca.account.sony.com/api/v1/ssocookie.");
        }

        return match.Value;
    }

    public async Task<IReadOnlyList<PsnGameItem>> ConnectWithNpssoAndSyncAsync(
        string rawNpssoInput,
        CancellationToken ct = default)
    {
        var npsso = ParseNpssoInput(rawNpssoInput);
        var accessCode = await ExchangeNpssoForAccessCodeAsync(npsso, ct).ConfigureAwait(false);
        var tokens = await ExchangeAccessCodeForTokensAsync(accessCode, ct).ConfigureAwait(false);
        SaveTokensEncrypted(tokens);

        return await SyncPlayedGamesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PsnGameItem>> SyncPlayedGamesAsync(CancellationToken ct = default)
    {
        var tokens = TryLoadTokens()
            ?? throw new InvalidOperationException("PlayStation Network is not linked yet.");

        if (tokens.AccessTokenExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(2))
        {
            if (tokens.RefreshTokenExpiresAt <= DateTimeOffset.UtcNow)
            {
                throw new InvalidOperationException("Your PSN session expired. Please reconnect with a fresh NPSSO token.");
            }

            tokens = await RefreshTokensAsync(tokens.RefreshToken, ct).ConfigureAwait(false);
            SaveTokensEncrypted(tokens);
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, UserGamesUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        req.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");

        using var res = await _apiHttpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!res.IsSuccessStatusCode)
        {
            var err = $"PSN game list request failed (HTTP {(int)res.StatusCode}).";
            lock (_sync) { _lastError = err; }
            throw new InvalidOperationException(err);
        }

        var parsedGames = ParsePlayedGamesResponse(body);

        // Preserve already-downloaded local disk thumbnail filenames before warming missing ones
        foreach (var g in parsedGames)
        {
            var sourceUrl = g.BannerUrl ?? g.IconUrl;
            if (!string.IsNullOrWhiteSpace(sourceUrl))
            {
                var expectedName = ComputeThumbCacheFileName(sourceUrl);
                if (File.Exists(Path.Combine(GameArtCacheDirectory, expectedName)))
                {
                    g.CachedThumbFileName = expectedName;
                }
            }
        }

        lock (_sync)
        {
            _cachedGames = parsedGames;
            _lastSyncedAt = DateTimeOffset.UtcNow;
            _lastError = null;
            SaveGamesCacheToDiskLocked();
        }

        await WarmDiskThumbnailCacheAsync(ct).ConfigureAwait(false);
        return GetCachedGames();
    }

    /// <summary>
    /// Downloads and downscales remote PSN game artwork into lightweight 440x248 local disk JPEGs
    /// (%APPDATA%\KyChi\game_art_cache) so row-virtualized cards can unload/reload textures in &lt;2ms
    /// without keeping multi-megabyte 4K PSN banners resident in WebView2 RAM.
    /// </summary>
    public async Task<bool> WarmDiskThumbnailCacheAsync(CancellationToken ct = default)
    {
        List<PsnGameItem> snapshot;
        lock (_sync)
        {
            snapshot = _cachedGames.ToList();
        }

        var updatedAny = false;
        foreach (var game in snapshot)
        {
            if (ct.IsCancellationRequested)
            {
                break;
            }

            var sourceUrl = game.BannerUrl ?? game.IconUrl;
            if (string.IsNullOrWhiteSpace(sourceUrl))
            {
                continue;
            }

            var thumbName = ComputeThumbCacheFileName(sourceUrl);
            var destPath = Path.Combine(GameArtCacheDirectory, thumbName);

            if (!File.Exists(destPath))
            {
                try
                {
                    var bytes = await _apiHttpClient.GetByteArrayAsync(sourceUrl, ct).ConfigureAwait(false);
                    SaveDownscaledThumbnailJpeg(bytes, destPath, targetWidth: 440, targetHeight: 248);
                }
                catch
                {
                    continue;
                }
            }

            if (!string.Equals(game.CachedThumbFileName, thumbName, StringComparison.OrdinalIgnoreCase))
            {
                game.CachedThumbFileName = thumbName;
                updatedAny = true;
            }
        }

        if (updatedAny)
        {
            lock (_sync)
            {
                SaveGamesCacheToDiskLocked();
            }
        }

        return updatedAny;
    }

    private static string ComputeThumbCacheFileName(string url)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();
        return $"psn-{hash}.jpg";
    }

    private static void SaveDownscaledThumbnailJpeg(byte[] rawImageBytes, string destPath, int targetWidth, int targetHeight)
    {
        using var ms = new MemoryStream(rawImageBytes);
        using var src = new Bitmap(ms);

        // Aspect-fill (center crop) into 16:9 440x248 thumbnail
        var scale = Math.Max((double)targetWidth / src.Width, (double)targetHeight / src.Height);
        var drawW = (int)Math.Round(src.Width * scale);
        var drawH = (int)Math.Round(src.Height * scale);
        var offsetX = (targetWidth - drawW) / 2;
        var offsetY = (targetHeight - drawH) / 2;

        using var thumb = new Bitmap(targetWidth, targetHeight, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(thumb))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.FromArgb(9, 13, 26));
            g.DrawImage(src, new Rectangle(offsetX, offsetY, drawW, drawH));
        }

        var jpegCodec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        var tempPath = $"{destPath}.tmp";
        if (jpegCodec is not null)
        {
            using var encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 86L);
            thumb.Save(tempPath, jpegCodec, encParams);
        }
        else
        {
            thumb.Save(tempPath, ImageFormat.Jpeg);
        }

        File.Move(tempPath, destPath, overwrite: true);
    }

    public void Disconnect()
    {
        lock (_sync)
        {
            _cachedGames = [];
            _lastSyncedAt = null;
            _lastError = null;

            try { if (File.Exists(_tokensFilePath)) File.Delete(_tokensFilePath); } catch { }
            try { if (File.Exists(_gamesCacheFilePath)) File.Delete(_gamesCacheFilePath); } catch { }
        }
    }

    public static List<PsnGameItem> ParsePlayedGamesResponse(string json)
    {
        var list = new List<PsnGameItem>();
        using var doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty("titles", out var titlesArr) ||
            titlesArr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in titlesArr.EnumerateArray())
        {
            var titleId = GetString(item, "titleId") ?? string.Empty;
            var name = GetString(item, "localizedName") ?? GetString(item, "name") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var category = GetString(item, "category") ?? "";
            var platform = category.Contains("ps4", StringComparison.OrdinalIgnoreCase) ? "PS4" : "PS5";

            var iconUrl = GetString(item, "localizedImageUrl") ?? GetString(item, "imageUrl");
            var bannerUrl = SelectBestConceptBannerUrl(item) ?? iconUrl;

            DateTimeOffset? lastPlayed = null;
            var lastPlayedRaw = GetString(item, "lastPlayedDateTime");
            if (!string.IsNullOrWhiteSpace(lastPlayedRaw) &&
                DateTimeOffset.TryParse(lastPlayedRaw, out var dt))
            {
                lastPlayed = dt;
            }

            var playCount = item.TryGetProperty("playCount", out var pc) && pc.TryGetInt32(out var pcVal)
                ? pcVal
                : 0;

            var durationRaw = GetString(item, "playDuration");

            list.Add(new PsnGameItem
            {
                TitleId = titleId,
                Name = name.Trim(),
                Platform = platform,
                IconUrl = iconUrl,
                BannerUrl = bannerUrl,
                LastPlayedAt = lastPlayed,
                PlayDurationFormatted = FormatIsoDuration(durationRaw),
                PlayCount = playCount,
                IsManual = false
            });
        }

        return list;
    }

    public static string? FormatIsoDuration(string? isoDuration)
    {
        if (string.IsNullOrWhiteSpace(isoDuration))
        {
            return null;
        }

        // Sony gamelist returns ISO-8601 durations like "PT228H56M33S" or "PT42M10S"
        var match = IsoDurationRegex().Match(isoDuration);
        if (!match.Success)
        {
            return null;
        }

        var hours = match.Groups["h"].Success && int.TryParse(match.Groups["h"].Value, out var h) ? h : 0;
        var mins = match.Groups["m"].Success && int.TryParse(match.Groups["m"].Value, out var m) ? m : 0;

        if (hours >= 10)
        {
            return $"{hours}h";
        }
        if (hours >= 1)
        {
            return mins > 0 ? $"{hours}h {mins}m" : $"{hours}h";
        }
        return mins >= 1 ? $"{mins}m" : "< 1m";
    }

    private static string? SelectBestConceptBannerUrl(JsonElement titleItem)
    {
        if (!titleItem.TryGetProperty("concept", out var concept) ||
            concept.ValueKind != JsonValueKind.Object ||
            !concept.TryGetProperty("media", out var media) ||
            media.ValueKind != JsonValueKind.Object ||
            !media.TryGetProperty("images", out var images) ||
            images.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? master = null;
        string? widescreen = null;
        string? fourByThree = null;
        string? fallback = null;

        foreach (var img in images.EnumerateArray())
        {
            var url = GetString(img, "url");
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            fallback ??= url;
            var type = GetString(img, "type") ?? string.Empty;
            if (type.Contains("SIXTEEN_BY_NINE", StringComparison.OrdinalIgnoreCase) ||
                type.Contains("GAMEHUB_COVER_ART", StringComparison.OrdinalIgnoreCase))
            {
                widescreen ??= url;
            }
            else if (type.Contains("MASTER", StringComparison.OrdinalIgnoreCase))
            {
                master ??= url;
            }
            else if (type.Contains("FOUR_BY_THREE", StringComparison.OrdinalIgnoreCase))
            {
                fourByThree ??= url;
            }
        }

        return widescreen ?? fourByThree ?? master ?? fallback;
    }

    private static async Task<string> ExchangeNpssoForAccessCodeAsync(string npsso, CancellationToken ct)
    {
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };

        var authorizeUrl =
            $"{AuthBaseUrl}/authorize?access_type=offline&client_id={Uri.EscapeDataString(ClientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}&response_type=code" +
            $"&scope={Uri.EscapeDataString(Scopes)}";

        using var req = new HttpRequestMessage(HttpMethod.Get, authorizeUrl);
        req.Headers.Add("Cookie", $"npsso={npsso}");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");

        using var res = await client.SendAsync(req, ct).ConfigureAwait(false);
        var location = res.Headers.Location?.ToString()
            ?? (res.Headers.TryGetValues("Location", out var vals) ? vals.FirstOrDefault() : null);

        if (string.IsNullOrWhiteSpace(location) || !location.Contains("code=", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Sony rejected the NPSSO token (it may have expired). Sign in at playstation.com, refresh ca.account.sony.com/api/v1/ssocookie, and paste the new code.");
        }

        var queryStart = location.IndexOf('?');
        var query = queryStart >= 0 ? location[(queryStart + 1)..] : location;
        var parsedQuery = HttpUtility.ParseQueryString(query);
        var code = parsedQuery["code"];

        if (string.IsNullOrWhiteSpace(code))
        {
            throw new InvalidOperationException("Failed to extract PSN authorization code from redirect header.");
        }

        return code;
    }

    private async Task<StoredPsnTokens> ExchangeAccessCodeForTokensAsync(string accessCode, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{AuthBaseUrl}/token");
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", BasicAuthSecret);
        req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = accessCode,
            ["redirect_uri"] = RedirectUri,
            ["grant_type"] = "authorization_code",
            ["token_format"] = "jwt"
        });

        return await SendTokenRequestAsync(req, ct).ConfigureAwait(false);
    }

    private async Task<StoredPsnTokens> RefreshTokensAsync(string refreshToken, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{AuthBaseUrl}/token");
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", BasicAuthSecret);
        req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
            ["token_format"] = "jwt",
            ["scope"] = Scopes
        });

        return await SendTokenRequestAsync(req, ct).ConfigureAwait(false);
    }

    private async Task<StoredPsnTokens> SendTokenRequestAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var res = await _apiHttpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"PSN OAuth token exchange failed (HTTP {(int)res.StatusCode}).");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var accessToken = GetString(root, "access_token")
            ?? throw new InvalidOperationException("PSN OAuth response missing access_token.");
        var refreshToken = GetString(root, "refresh_token") ?? string.Empty;
        var expiresIn = root.TryGetProperty("expires_in", out var ei) && ei.TryGetInt32(out var eiSec) ? eiSec : 3600;
        var refreshExpiresIn = root.TryGetProperty("refresh_token_expires_in", out var rei) && rei.TryGetInt32(out var reiSec)
            ? reiSec
            : 60 * 60 * 24 * 60;

        var now = DateTimeOffset.UtcNow;
        return new StoredPsnTokens
        {
            AccessToken = accessToken,
            AccessTokenExpiresAt = now.AddSeconds(expiresIn),
            RefreshToken = refreshToken,
            RefreshTokenExpiresAt = now.AddSeconds(refreshExpiresIn)
        };
    }

    private void SaveTokensEncrypted(StoredPsnTokens tokens)
    {
        lock (_sync)
        {
            var plainBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(tokens, ConfigManager.JsonOptions));
            var encrypted = ProtectedData.Protect(plainBytes, DpapiEntropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(_tokensFilePath, encrypted);
        }
    }

    private StoredPsnTokens? TryLoadTokens()
    {
        if (!File.Exists(_tokensFilePath))
        {
            return null;
        }

        try
        {
            var encrypted = File.ReadAllBytes(_tokensFilePath);
            var plainBytes = ProtectedData.Unprotect(encrypted, DpapiEntropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<StoredPsnTokens>(Encoding.UTF8.GetString(plainBytes), ConfigManager.JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void LoadGamesCacheFromDisk()
    {
        if (!File.Exists(_gamesCacheFilePath))
        {
            return;
        }

        try
        {
            var raw = File.ReadAllText(_gamesCacheFilePath);
            var env = JsonSerializer.Deserialize<CachedGamesEnvelope>(raw, ConfigManager.JsonOptions);
            if (env is not null)
            {
                _cachedGames = env.Games ?? [];
                _lastSyncedAt = env.LastSyncedAt;
            }
        }
        catch
        {
            // Ignore malformed cache.
        }
    }

    private void SaveGamesCacheToDiskLocked()
    {
        try
        {
            var env = new CachedGamesEnvelope
            {
                LastSyncedAt = _lastSyncedAt ?? DateTimeOffset.UtcNow,
                Games = _cachedGames
            };
            var tmp = $"{_gamesCacheFilePath}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(env, ConfigManager.JsonOptions));
            File.Move(tmp, _gamesCacheFilePath, overwrite: true);
        }
        catch
        {
            // Non-fatal cache write failure.
        }
    }

    private static HttpClient CreateDefaultApiClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        return client;
    }

    private static string? GetString(JsonElement obj, string prop) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    [GeneratedRegex(@"[A-Za-z0-9]{64}")]
    private static partial Regex NpssoTokenRegex();

    [GeneratedRegex(@"^PT(?:(?<h>\d+)H)?(?:(?<m>\d+)M)?(?:(?<s>\d+(?:\.\d+)?)S)?$", RegexOptions.IgnoreCase)]
    private static partial Regex IsoDurationRegex();
}
