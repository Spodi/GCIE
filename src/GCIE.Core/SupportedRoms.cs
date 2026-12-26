using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace GCIE
{
    /// <summary>
    /// The content of the lists of supported ROMs: where they come from, how they are updated and how a ROM is looked up.
    /// How a file is downloaded and where the lists are kept is up to the caller, because that differs: HashList does it for the
    /// program and the PowerShell module (HttpClient, a file in the cache folder), the web app leaves it to the browser.
    /// </summary>
    public class SupportedRoms
    {
        private const string Owner = "HarbourMasters";
        private const string RawFile = "/docs/supportedHashes.json";
        private static readonly KeyValuePair<string, string>[] Ports =
        {
            new KeyValuePair<string, string>("Shipwright", "SoH"),
            new KeyValuePair<string, string>("2ship2harkinian", "2S2H"),
        };

        public IReadOnlyList<SupportedHash> Hashes { get; private set; } = new SupportedHash[0];

        /// <summary>Time of the last update. An hour earlier if not every port could be updated, so the next run tries again.</summary>
        public DateTimeOffset? LastUpdate { get; private set; }

        /// <summary>At least one port could not be updated (its old list was used, if there was one).</summary>
        public bool UpdateFailed { get; private set; }

        /// <summary>The lists are older than an hour.</summary>
        public bool IsOutdated => !LastUpdate.HasValue || LastUpdate.Value.AddHours(1) <= DateTimeOffset.Now;

        /// <summary>Reads the text written by Serialize. Throws if it is not valid JSON.</summary>
        public static SupportedRoms Parse(string json)
        {
            JsonObject data = Json.Parse(json) as JsonObject;
            SupportedRoms result = new SupportedRoms { LastUpdate = ParseDate(data?["lastUpdate"]) };
            List<SupportedHash> hashes = ReadHashArray(data?["Hashes"], null, null);
            if (hashes != null)
            {
                result.Hashes = hashes;
            }
            return result;
        }

        public string Serialize()
        {
            return Json.Serialize(new JsonObject
            {
                { "Hashes", Hashes.Select(h => h.ToJson()).ToList() },
                { "lastUpdate", LastUpdate },
            });
        }

        /// <summary>
        /// Downloads the lists of all ports from GitHub. A port that can't be updated keeps its old list. Doesn't throw if a
        /// download fails, see UpdateFailed. If there is nothing at all, Hashes is empty.
        /// </summary>
        /// <param name="old">The lists of the last update, or null.</param>
        /// <param name="download">Gets the text behind an address. Has to throw if that fails.</param>
        public static async Task<SupportedRoms> UpdateAsync(SupportedRoms old, Func<string, Task<string>> download, ILog log)
        {
            DateTimeOffset now = DateTimeOffset.Now;
            SupportedRoms result = new SupportedRoms();
            List<SupportedHash> hashes = new List<SupportedHash>();
            foreach (KeyValuePair<string, string> port in Ports)
            {
                List<SupportedHash> fresh = await GetHashesAsync(port.Key, port.Value, download, log);
                if (fresh != null && fresh.Count > 0)
                {
                    hashes.AddRange(fresh);
                    continue;
                }
                // Fall back to the hashes of this port from the last successful update. Outdated hashes are better than none at all.
                result.UpdateFailed = true;
                List<SupportedHash> previous = old?.Hashes.Where(h => h.Port == port.Value).ToList();
                if (previous != null && previous.Count > 0)
                {
                    log.Warning("Could not update the list of supported ROMs of " + port.Value + " from GitHub. Using the list from the last successful update.");
                    hashes.AddRange(previous);
                }
                else
                {
                    log.Warning("Could not update the list of supported ROMs of " + port.Value + " from GitHub.");
                }
            }
            result.Hashes = hashes;
            // Not every port could be updated: the result is still worth saving (new hashes where the update worked, old ones
            // where it failed), but marked as outdated, so the next run tries again instead of waiting an hour.
            result.LastUpdate = result.UpdateFailed ? now.AddHours(-1) : now;
            return result;
        }

        /// <summary>Every list that contains the SHA1. Empty if there is none.</summary>
        public RomMatch[] Find(string sha1)
        {
            // A hash can be in more than one list (e.g. of two ports): every list is a match of its own,
            // but exact duplicates (same port, version and name) are returned only once.
            return Hashes.Where(h => string.Equals(h.Sha1, sha1, StringComparison.OrdinalIgnoreCase))
                .GroupBy(h => h.Port + "\n" + h.Version + "\n" + h.Name)
                .Select(g => new RomMatch { Port = g.First().Port, Version = g.First().Version, Name = g.First().Name })
                .ToArray();
        }

        /// <summary>Downloads the list of supported ROMs of one port. Returns null if it fails (reported as warning, not as error).</summary>
        private static async Task<List<SupportedHash>> GetHashesAsync(string repo, string port, Func<string, Task<string>> download, ILog log)
        {
            // The only API request: the tag of the latest release
            string latestTag;
            try
            {
                JsonObject release = Json.Parse(await download("https://api.github.com/repos/" + Owner + "/" + repo + "/releases/latest")) as JsonObject;
                latestTag = release?.GetString("tag_name");
                if (string.IsNullOrEmpty(latestTag))
                {
                    throw new InvalidDataException("The answer contains no tag name.");
                }
            }
            catch (Exception e)
            {
                // A warning, not an error: a failed update is not an error of the check, the old list is used then.
                log.Warning("Could not get the latest release of " + repo + " from GitHub: " + Errors.GetInnerMessage(e));
                return null;
            }

            // raw.githubusercontent.com accepts tag names directly, so the commit of the tag doesn't have to be looked up.
            // "refs/tags/" makes sure the tag is used, even if a branch has the same name.
            List<SupportedHash> content = null;
            try
            {
                content = ReadHashArray(Json.Parse(await download("https://raw.githubusercontent.com/" + Owner + "/" + repo + "/refs/tags/" + latestTag + RawFile)), port, latestTag);
            }
            catch (Exception e)
            {
                log.Verbose("Could not download the list of supported ROMs of release " + latestTag + " of " + repo + ": " + Errors.GetInnerMessage(e));
            }

            if (content == null || content.Count == 0)
            {
                log.Warning("Could not download the list of supported ROMs of the latest release of " + repo + ". Falling back to the default branch.");
                // "HEAD" stands for the default branch of the repository, so its name doesn't have to be requested from the API.
                try
                {
                    content = ReadHashArray(Json.Parse(await download("https://raw.githubusercontent.com/" + Owner + "/" + repo + "/HEAD" + RawFile)), port, "default branch");
                }
                catch (Exception e)
                {
                    log.Verbose("Could not download the list of supported ROMs of the default branch of " + repo + ": " + Errors.GetInnerMessage(e));
                }
            }
            return content;
        }

        private static List<SupportedHash> ReadHashArray(object value, string port, string version)
        {
            if (!(value is List<object> list))
            {
                return null;
            }
            return list.Select(v => SupportedHash.FromJson(v, port, version))
                .Where(h => h != null && !string.IsNullOrEmpty(h.Sha1))
                .ToList();
        }

        /// <summary>Accepts ISO 8601 and the "\/Date(ms)\/" form that Windows PowerShell 5.1 writes.</summary>
        internal static DateTimeOffset? ParseDate(object value)
        {
            if (value is JsonObject obj)
            {
                // Windows PowerShell 5.1 writes a DateTimeOffset as an object with all its properties
                value = obj["UtcDateTime"] ?? obj["DateTime"];
            }
            if (!(value is string text))
            {
                return null;
            }
            Match m = Regex.Match(text, @"^/Date\((-?\d+)([+-]\d{4})?\)/$");
            if (m.Success)
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            }
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTimeOffset result))
            {
                return result;
            }
            return null;
        }
    }
}
