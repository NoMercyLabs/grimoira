using System.Text.RegularExpressions;

namespace Grimoira.Store.Data;

/// <summary>
/// Removes token-shaped strings from text before it lands in a store (docs/RESTRUCTURE.md, design
/// checklist "Secrets in outputs"): JWTs, <c>Bearer &lt;token&gt;</c> headers, and common key prefixes
/// (GitHub, OpenAI, AWS, Slack, PEM private keys). Shared by the new <c>IndexChatTool</c> (Grimoira.Memory)
/// and today's grimoira.cs <c>IndexChat</c>, because grimoira.cs is what runs in production today and this is a
/// security fix. Ordinary text, code and hashes (git SHAs, sha256 digests) are left alone — they carry
/// no dots-and-dashes token shape and no key prefix.
/// </summary>
public static partial class SecretScrubber
{
    // Order matters: PEM blocks and Bearer headers are consumed whole first, so a JWT sitting inside
    // either of them is counted once, under the outer kind, not twice.
    private static readonly (string Kind, Regex Pattern)[] Patterns =
    [
        ("private-key", PrivateKeyBlock()),
        ("bearer", BearerHeader()),
        ("jwt", JsonWebToken()),
        ("github", GithubToken()),
        ("openai", OpenAiKey()),
        ("aws", AwsAccessKeyId()),
        ("slack", SlackToken()),
    ];

    /// <summary>What replaces the whole text when a scrub pattern times out (see <see cref="Redact(string)"/>).</summary>
    public const string TimedOutMarker = "[redacted: scrub timed out]";

    /// <summary>The counts key reported when a scrub pattern timed out.</summary>
    public const string TimedOutKind = "scrub-timeout";

    /// <summary>Replaces every token-shaped string with <c>[redacted:&lt;kind&gt;]</c> and returns the
    /// scrubbed text plus how many of each kind were found. Fails closed: when any pattern runs past the
    /// shared match timeout, the whole text is replaced by <see cref="TimedOutMarker"/> and counted under
    /// <see cref="TimedOutKind"/>, so text that could not be checked is never returned or stored.</summary>
    public static (string Text, IReadOnlyDictionary<string, int> Counts) Redact(string text) => Redact(text, Patterns);

    // The seam the tests use to inject a pattern that never finishes (Grimoira.Store.Tests sees internals).
    internal static (string Text, IReadOnlyDictionary<string, int> Counts) Redact(
        string text, IReadOnlyList<(string Kind, Regex Pattern)> patterns)
    {
        Dictionary<string, int> counts = [];
        string result = text;
        try
        {
            foreach ((string kind, Regex pattern) in patterns)
            {
                result = pattern.Replace(result, _ =>
                {
                    counts[kind] = counts.GetValueOrDefault(kind) + 1;
                    return $"[redacted:{kind}]";
                });
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return (TimedOutMarker, new Dictionary<string, int> { [TimedOutKind] = 1 });
        }
        return (result, counts);
    }

    // The body stops at the next header: an unbounded lazy body rescanned the whole remaining text from every
    // footer-less header (quadratic), which a hostile chat line could use to outrun the match timeout.
    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----(?:(?!-----BEGIN )[\s\S])*?-----END [A-Z ]*PRIVATE KEY-----", RegexOptions.None, RegexTimeout.Milliseconds)]
    private static partial Regex PrivateKeyBlock();
    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-_.+/=]{10,}", RegexOptions.None, RegexTimeout.Milliseconds)]
    private static partial Regex BearerHeader();
    [GeneratedRegex(@"(?<![A-Za-z0-9_-])[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}(?![A-Za-z0-9_-])", RegexOptions.None, RegexTimeout.Milliseconds)]
    private static partial Regex JsonWebToken();
    [GeneratedRegex(@"\b(?:gh[pousr]_|github_pat_)[A-Za-z0-9_]{20,}\b", RegexOptions.None, RegexTimeout.Milliseconds)]
    private static partial Regex GithubToken();
    // Prefixed keys (sk-proj-, sk-ant-) carry dashes and underscores in the body; plain sk- keys do not.
    [GeneratedRegex(@"\bsk-(?:(?:ant|proj|svcacct|admin)-[A-Za-z0-9_-]{20,}(?![A-Za-z0-9_-])|[A-Za-z0-9]{20,}\b)", RegexOptions.None, RegexTimeout.Milliseconds)]
    private static partial Regex OpenAiKey();
    [GeneratedRegex(@"\b(?:AKIA|ASIA)[A-Z0-9]{12,}\b", RegexOptions.None, RegexTimeout.Milliseconds)]
    private static partial Regex AwsAccessKeyId();
    [GeneratedRegex(@"\bxox[baprs]-[A-Za-z0-9-]{10,}\b", RegexOptions.None, RegexTimeout.Milliseconds)]
    private static partial Regex SlackToken();
}
