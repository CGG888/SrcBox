using System.Security.Cryptography;
using System.Text;

namespace LibmpvIptvClient.Services.Vod;

/// <summary>Creates and verifies the password protecting the adult-content filter.</summary>
public static class VodAdultProtection
{
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;
    public const int DefaultIterations = 600_000;
    public const int MinIterations = 100_000;
    public const int MaxIterations = 2_000_000;
    const int SaltSize = 16;
    const int HashSize = 32;

    public static bool IsActive(VodSettings? settings) => settings?.AdultFilterEnabled == true;

    public static bool IsCredentialValid(VodSettings? settings)
    {
        if (settings == null || settings.AdultPasswordIterations < MinIterations || settings.AdultPasswordIterations > MaxIterations)
            return false;
        try
        {
            return Convert.FromBase64String(settings.AdultPasswordSalt ?? string.Empty).Length == SaltSize
                && Convert.FromBase64String(settings.AdultPasswordHash ?? string.Empty).Length == HashSize;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string? ValidateNewPassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength) return "too_short";
        if (password.Length > MaxPasswordLength) return "too_long";
        return null;
    }

    static byte[] Derive(string password, byte[] salt, int iterations)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashSize);

    public static void SetPassword(VodSettings settings, string password, int iterations = DefaultIterations)
    {
        if (ValidateNewPassword(password) != null) throw new ArgumentException("Password does not meet policy.", nameof(password));
        if (iterations < MinIterations || iterations > MaxIterations) throw new ArgumentOutOfRangeException(nameof(iterations));
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        settings.AdultPasswordSalt = Convert.ToBase64String(salt);
        settings.AdultPasswordHash = Convert.ToBase64String(Derive(password, salt, iterations));
        settings.AdultPasswordIterations = iterations;
        settings.AdultFilterEnabled = true;
    }

    public static bool VerifyPassword(VodSettings? settings, string? password)
    {
        if (settings == null || string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength || !IsCredentialValid(settings)) return false;
        try
        {
            var salt = Convert.FromBase64String(settings.AdultPasswordSalt);
            var expected = Convert.FromBase64String(settings.AdultPasswordHash);
            var actual = Derive(password, salt, settings.AdultPasswordIterations);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static void Disable(VodSettings settings)
    {
        settings.AdultFilterEnabled = false;
        settings.AdultPasswordSalt = string.Empty;
        settings.AdultPasswordHash = string.Empty;
        settings.AdultPasswordIterations = 0;
    }
}

/// <summary>Conservative metadata-only classifier used while the adult filter is active.</summary>
public static class VodAdultContentFilter
{
    static readonly string[] Terms = new[]
    {
        "伦理片", "倫理片", "福利片", "福利电影", "午夜福利", "情色片", "色情片", "成人片", "成人电影", "成人影片",
        "成人视频", "成人动漫", "成人漫画", "成人直播", "成人自拍", "成人小说", "三级片", "三級片", "四级片", "限制级",
        "限制級", "无码", "無碼", "有码", "有碼", "女优", "女優", "里番", "裏番", "肉番", "av女优", "av女優", "国产av",
        "國產av", "日本av", "欧美av", "歐美av", "韩国av", "韓國av", "麻豆传媒", "麻豆傳媒", "91视频", "porn", "porno",
        "hentai", "nsfw", "xxx", "r18", "r-18", "18禁", "av片", "做爱", "做愛", "性交", "口交", "中出", "无套", "無套",
        "乱伦", "亂倫", "偷拍", "迷奸", "迷姦", "巨乳", "成人向", "アダルト", "エロ動画", "えろ", "无码av", "無碼av"
    }.Select(VodText.Normalize).Where(t => t.Length > 0).Distinct().ToArray();

    static readonly HashSet<string> AdultTypeLabels = new(StringComparer.Ordinal)
    {
        "av", "adult", "erotic", "porn", "porno", "hentai", "nsfw", "r18", "xxx", "伦理", "倫理", "福利", "情色", "色情", "成人"
    };

    // Category labels used by LibreTV's adult filter. These are matched against the category only
    // because words such as "福利" or "cosplay" would otherwise hide ordinary titles and cast names.
    static readonly string[] AdultCategoryKeywords = new[]
    {
        "伦理片", "福利", "福利片", "日本伦理", "日本福利", "日本福利片", "日本伦理片", "擦边短剧", "擦边", "韩国伦理",
        "里番动漫", "门事件", "萝莉少女", "制服诱惑", "国产传媒", "cosplay", "黑丝诱惑", "无码", "日本无码", "有码",
        "日本有码", "swag", "网红主播", "色情片", "同性片", "福利视频", "无码高清", "有码高清", "91视频", "自拍偷拍",
        "mini传媒"
    }.Select(VodText.Normalize).Where(t => t.Length > 0).Distinct().ToArray();

    public static bool IsAdult(VodItem? item)
    {
        if (item == null) return false;
        var type = VodText.Normalize(item.TypeName);
        if (AdultTypeLabels.Contains(type) || AdultCategoryKeywords.Any(k => type.Contains(k, StringComparison.Ordinal))) return true;
        var text = VodText.Normalize(string.Join(" ", item.Title, item.TypeName, item.Remarks, item.Area, item.Actor, item.Director));
        return Terms.Any(term => text.Contains(term, StringComparison.Ordinal));
    }

    public static IReadOnlyList<VodItem> Filter(IEnumerable<VodItem>? items, VodSettings? settings)
    {
        if (items == null) return Array.Empty<VodItem>();
        return VodAdultProtection.IsActive(settings) ? items.Where(i => !IsAdult(i)).ToList() : items.ToList();
    }

    public static IReadOnlyList<T> Filter<T>(IEnumerable<T>? items, Func<T, bool> isAdult, VodSettings? settings)
    {
        if (items == null) return Array.Empty<T>();
        return VodAdultProtection.IsActive(settings) ? items.Where(i => !isAdult(i)).ToList() : items.ToList();
    }
}
