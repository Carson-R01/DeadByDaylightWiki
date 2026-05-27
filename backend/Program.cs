using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyOrigin()
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

builder.Services.AddHttpClient("techial", client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
});

builder.Services.AddHttpClient("wiki", client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("DeadByDaylightWikiStarter/1.0");
});

var app = builder.Build();

if (!app.Urls.Any())
{
    app.Urls.Add("http://127.0.0.1:5001");
}

app.UseCors();

var upstreamBase = (Environment.GetEnvironmentVariable("TECHIAL_API_BASE") ?? string.Empty).TrimEnd('/');
const string WikiDatatableUrl = "https://deadbydaylight.wiki.gg/wiki/Module:Datatable?action=raw";
const string WikiLoadoutUrl = "https://deadbydaylight.wiki.gg/wiki/Module:Datatable/Loadout?action=raw";
const string WikiApiUrl = "https://deadbydaylight.wiki.gg/api.php";
var dataPath = Path.Combine(app.Environment.ContentRootPath, "data");
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    WriteIndented = true
};
var cacheDuration = TimeSpan.FromMinutes(30);
var cacheLock = new SemaphoreSlim(1, 1);
JsonArray? cachedCharacters = null;
DateTimeOffset charactersCacheExpiresAt = DateTimeOffset.MinValue;
JsonArray? cachedPerks = null;
DateTimeOffset perksCacheExpiresAt = DateTimeOffset.MinValue;

app.MapGet("/api/status", () => Results.Json(new
{
    upstreamConfigured = !string.IsNullOrWhiteSpace(upstreamBase),
    upstreamBase = string.IsNullOrWhiteSpace(upstreamBase) ? null : upstreamBase,
    source = "Wiki.gg raw modules, then Techial-compatible API, then local fallback JSON"
}, jsonOptions));

app.MapGet("/api/characters", async (string? type, IHttpClientFactory httpClientFactory) =>
{
    var characters = await GetCharacters(type, httpClientFactory);
    return Results.Json(characters, jsonOptions);
});

app.MapGet("/api/perks", async (IHttpClientFactory httpClientFactory) =>
{
    var perks = await GetPerks(httpClientFactory);
    return Results.Json(perks, jsonOptions);
});

app.MapGet("/api/shrineofsecrets", async () =>
{
    var shrine = await ReadLocalJson("shrineofsecrets.json");
    return Results.Json(shrine, jsonOptions);
});

app.Run();

async Task<JsonNode?> ReadLocalJson(string fileName)
{
    var file = await File.ReadAllTextAsync(Path.Combine(dataPath, fileName));
    return JsonNode.Parse(file);
}

async Task<JsonNode?> FetchUpstream(string path, IHttpClientFactory httpClientFactory)
{
    if (string.IsNullOrWhiteSpace(upstreamBase))
    {
        throw new InvalidOperationException("TECHIAL_API_BASE is not configured");
    }

    var client = httpClientFactory.CreateClient("techial");
    using var response = await client.GetAsync($"{upstreamBase}{path}");
    response.EnsureSuccessStatusCode();

    var json = await response.Content.ReadAsStringAsync();
    return JsonNode.Parse(json);
}

async Task<JsonArray> GetCharacters(string? type, IHttpClientFactory httpClientFactory)
{
    var characters = await GetOrRefreshCharacters(httpClientFactory);
    return FilterCharacters(characters, type);
}

async Task<JsonArray> GetOrRefreshCharacters(IHttpClientFactory httpClientFactory)
{
    if (cachedCharacters is not null && DateTimeOffset.UtcNow < charactersCacheExpiresAt)
    {
        return CloneArray(cachedCharacters);
    }

    await cacheLock.WaitAsync();
    try
    {
        if (cachedCharacters is not null && DateTimeOffset.UtcNow < charactersCacheExpiresAt)
        {
            return CloneArray(cachedCharacters);
        }

        JsonArray characters;

        try
        {
            characters = await GetWikiCharacters(httpClientFactory);
        }
        catch
        {
            try
            {
                var survivorsData = await FetchUpstream("/API/V1/survivors", httpClientFactory);
                var killersData = await FetchUpstream("/API/V1/killers", httpClientFactory);

                var survivors = survivorsData?["survivors"]?.AsArray()
                    .Select(NormalizeSurvivor)
                    .ToArray() ?? [];

                var killers = killersData?["killers"]?.AsArray()
                    .Select(NormalizeKiller)
                    .ToArray() ?? [];

                characters = [.. survivors, .. killers];
            }
            catch
            {
                var local = await ReadLocalJson("characters.json");
                characters = local?.AsArray() ?? [];
            }
        }

        cachedCharacters = CloneArray(characters);
        charactersCacheExpiresAt = DateTimeOffset.UtcNow.Add(cacheDuration);
        return CloneArray(characters);
    }
    finally
    {
        cacheLock.Release();
    }
}

async Task<JsonArray> GetPerks(IHttpClientFactory httpClientFactory)
{
    if (cachedPerks is not null && DateTimeOffset.UtcNow < perksCacheExpiresAt)
    {
        return CloneArray(cachedPerks);
    }

    await cacheLock.WaitAsync();
    try
    {
        if (cachedPerks is not null && DateTimeOffset.UtcNow < perksCacheExpiresAt)
        {
            return CloneArray(cachedPerks);
        }

        JsonArray perks;

        try
        {
            perks = await GetWikiPerks(httpClientFactory);
        }
        catch
        {
            try
            {
                var survivorPerkData = await FetchUpstream("/API/V1/survivor_perks", httpClientFactory);
                var killerPerkData = await FetchUpstream("/API/V1/killer_perks", httpClientFactory);

                perks = [];

                foreach (var perk in survivorPerkData?["perks"]?.AsArray() ?? [])
                {
                    perks.Add(NormalizePerk(perk, "survivor"));
                }

                foreach (var perk in killerPerkData?["perks"]?.AsArray() ?? [])
                {
                    perks.Add(NormalizePerk(perk, "killer"));
                }
            }
            catch
            {
                perks = (await ReadLocalJson("perks.json"))?.AsArray() ?? [];
            }
        }

        cachedPerks = CloneArray(perks);
        perksCacheExpiresAt = DateTimeOffset.UtcNow.Add(cacheDuration);
        return CloneArray(perks);
    }
    finally
    {
        cacheLock.Release();
    }
}

async Task<JsonArray> GetWikiCharacters(IHttpClientFactory httpClientFactory)
{
    var raw = await FetchText(WikiDatatableUrl, httpClientFactory);
    var survivorsSection = ExtractSection(raw, "survivors = {", "p.survivors = survivors");
    var killersSection = ExtractSection(raw, "killers = {", "p.killers = killers");

    var characters = new JsonArray();

    foreach (var survivor in ParseWikiCharacters(survivorsSection, "survivor"))
    {
        characters.Add(survivor);
    }

    foreach (var killer in ParseWikiCharacters(killersSection, "killer"))
    {
        characters.Add(killer);
    }

    if (characters.Count == 0)
    {
        throw new InvalidOperationException("No Wiki.gg characters parsed");
    }

    await AddWikiImages(characters, httpClientFactory);
    return characters;
}

async Task<JsonArray> GetWikiPerks(IHttpClientFactory httpClientFactory)
{
    var raw = await FetchText(WikiLoadoutUrl, httpClientFactory);
    var perkSection = ExtractSection(raw, "p.perks = {", "p.perksCount");
    var perks = new JsonArray();

    foreach (var line in perkSection.Split('\n'))
    {
        var match = Regex.Match(line, "^\\s*\\[\"(?<name>.+?)\"\\]\\s*=\\s*\\{(?<body>.*)\\},?\\s*$");
        if (!match.Success)
        {
            continue;
        }

        var body = match.Groups["body"].Value;
        if (body.Contains("unused = true", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        var charType = ExtractLuaString(body, "charType");
        if (charType is not ("S" or "K"))
        {
            continue;
        }

        var name = match.Groups["name"].Value;
        var role = charType == "S" ? "survivor" : "killer";
        var id = ExtractLuaNumber(body, "id") ?? Slug(name);

        perks.Add(new JsonObject
        {
            ["id"] = id,
            ["displayName"] = name,
            ["name"] = name,
            ["wikiTitle"] = name,
            ["role"] = role,
            ["characterId"] = ExtractLuaNumber(body, "character"),
            ["patch"] = ExtractLuaString(body, "patch"),
            ["source"] = "wiki.gg"
        });
    }

    if (perks.Count == 0)
    {
        throw new InvalidOperationException("No Wiki.gg perks parsed");
    }

    await AddWikiImages(perks, httpClientFactory);
    return perks;
}

async Task AddWikiImages(JsonArray items, IHttpClientFactory httpClientFactory)
{
    var titles = items
        .Select(item => item?["wikiTitle"]?.GetValue<string>() ?? item?["displayName"]?.GetValue<string>())
        .Where(title => !string.IsNullOrWhiteSpace(title))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    var images = await FetchWikiImages(titles!, httpClientFactory);

    foreach (var item in items.OfType<JsonObject>())
    {
        var title = item["wikiTitle"]?.GetValue<string>() ?? item["displayName"]?.GetValue<string>();
        if (title is not null && images.TryGetValue(title, out var imageUrl))
        {
            item["iconUrl"] = imageUrl;
        }

        if (item["role"]?.GetValue<string>() == "EPlayerRole::VE_Slasher" &&
            IsGenericKillerIcon(item["iconUrl"]?.GetValue<string>()))
        {
            var fallback = item["portraitUrl"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(fallback))
            {
                item["iconUrl"] = fallback;
            }
        }
    }
}

async Task<Dictionary<string, string>> FetchWikiImages(string[] titles, IHttpClientFactory httpClientFactory)
{
    var images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var client = httpClientFactory.CreateClient("wiki");

    foreach (var chunk in titles.Chunk(50))
    {
        var query = string.Join('|', chunk);
        var url = $"{WikiApiUrl}?action=query&format=json&prop=pageimages&piprop=thumbnail&pithumbsize=64&redirects=1&titles={Uri.EscapeDataString(query)}";
        var raw = await client.GetStringAsync(url);
        var root = JsonNode.Parse(raw);
        var pages = root?["query"]?["pages"]?.AsObject();

        if (pages is null)
        {
            continue;
        }

        foreach (var page in pages)
        {
            var title = page.Value?["title"]?.GetValue<string>();
            var source = page.Value?["thumbnail"]?["source"]?.GetValue<string>();

            if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(source))
            {
                images[title] = source;
            }
        }
    }

    return images;
}

async Task<string> FetchText(string url, IHttpClientFactory httpClientFactory)
{
    var client = httpClientFactory.CreateClient("wiki");
    return await client.GetStringAsync(url);
}

string ExtractSection(string raw, string startMarker, string endMarker)
{
    var start = raw.IndexOf(startMarker, StringComparison.Ordinal);
    if (start < 0)
    {
        throw new InvalidOperationException($"Could not find section start: {startMarker}");
    }

    var end = raw.IndexOf(endMarker, start, StringComparison.Ordinal);
    if (end < 0)
    {
        throw new InvalidOperationException($"Could not find section end: {endMarker}");
    }

    return raw[start..end];
}

IEnumerable<JsonObject> ParseWikiCharacters(string section, string type)
{
    foreach (var line in section.Split('\n'))
    {
        var match = Regex.Match(line, "\\{\\s*id\\s*=\\s*(?<id>\\d+)\\s*,\\s*name\\s*=\\s*(?<quote>[\"'])(?<name>.*?)(\\k<quote>)");
        if (!match.Success)
        {
            continue;
        }

        var sourceName = match.Groups["name"].Value;
        var role = type == "survivor" ? "EPlayerRole::VE_Camper" : "EPlayerRole::VE_Slasher";
        var displayName = type == "survivor" ? sourceName : $"The {sourceName}";
        var body = line[(match.Index + match.Length)..];
        var realName = ExtractLuaString(body, "realName");
        var portraitFile = ExtractLuaString(body, "portrait");
        var wikiTitle = type == "killer" && !string.IsNullOrWhiteSpace(realName) ? realName : displayName;

        yield return new JsonObject
        {
            ["id"] = $"{type}-{match.Groups["id"].Value}",
            ["displayName"] = displayName,
            ["name"] = displayName,
            ["wikiTitle"] = wikiTitle,
            ["shortName"] = ExtractLuaString(body, "shortName"),
            ["realName"] = realName,
            ["power"] = ExtractLuaString(body, "power"),
            ["portraitUrl"] = type == "killer" ? BuildWikiFileRedirectUrl(portraitFile ?? $"New Store {sourceName}.png") : null,
            ["role"] = role,
            ["source"] = "wiki.gg"
        };
    }
}

bool IsGenericKillerIcon(string? url)
{
    return string.IsNullOrWhiteSpace(url) || url.Contains("IconHelpLoading_killer", StringComparison.OrdinalIgnoreCase);
}

string? BuildWikiFileRedirectUrl(string? fileName)
{
    if (string.IsNullOrWhiteSpace(fileName))
    {
        return null;
    }

    return $"https://deadbydaylight.wiki.gg/wiki/Special:Redirect/file/{Uri.EscapeDataString(fileName.Replace(' ', '_'))}";
}

string? ExtractLuaString(string text, string key)
{
    var match = Regex.Match(text, $"{Regex.Escape(key)}\\s*=\\s*(?<quote>[\"'])(?<value>.*?)(\\k<quote>)");
    return match.Success ? match.Groups["value"].Value : null;
}

string? ExtractLuaNumber(string text, string key)
{
    var match = Regex.Match(text, $"{Regex.Escape(key)}\\s*=\\s*(?<value>\\d+)");
    return match.Success ? match.Groups["value"].Value : null;
}

JsonArray FilterCharacters(IEnumerable<JsonNode?> characters, string? type)
{
    var filtered = characters.Where(character =>
    {
        if (character is null)
        {
            return false;
        }

        var role = character["role"]?.GetValue<string>();

        return type switch
        {
            "survivor" => role == "EPlayerRole::VE_Camper",
            "killer" => role == "EPlayerRole::VE_Slasher",
            _ => true
        };
    });

    var output = new JsonArray();
    foreach (var character in filtered)
    {
        output.Add(character?.DeepClone());
    }

    return output;
}

JsonArray CloneArray(JsonArray array)
{
    return array.DeepClone().AsArray();
}

JsonObject NormalizeSurvivor(JsonNode? survivor)
{
    var name = GetString(survivor, "name");
    var id = GetString(survivor, "_id", "URIName") ?? Slug(name);

    return new JsonObject
    {
        ["id"] = id,
        ["displayName"] = name,
        ["name"] = name,
        ["role"] = "EPlayerRole::VE_Camper",
        ["iconUrl"] = GetString(survivor, "iconURL"),
        ["link"] = GetString(survivor, "link")
    };
}

JsonObject NormalizeKiller(JsonNode? killer)
{
    var name = GetString(killer, "name", "killerName");
    var id = GetString(killer, "_id", "URIName") ?? Slug(name);

    return new JsonObject
    {
        ["id"] = id,
        ["displayName"] = name,
        ["name"] = name,
        ["killerName"] = GetString(killer, "killerName"),
        ["role"] = "EPlayerRole::VE_Slasher",
        ["iconUrl"] = GetString(killer, "iconURL"),
        ["link"] = GetString(killer, "link")
    };
}

JsonObject NormalizePerk(JsonNode? perk, string role)
{
    var name = GetString(perk, "name");
    var id = GetString(perk, "_id", "URIName") ?? Slug(name);

    return new JsonObject
    {
        ["id"] = id,
        ["displayName"] = name,
        ["name"] = name,
        ["role"] = role,
        ["characterName"] = GetString(perk, "characterName"),
        ["description"] = GetString(perk, "contentText"),
        ["iconUrl"] = GetString(perk, "iconURL")
    };
}

string? GetString(JsonNode? node, params string[] keys)
{
    foreach (var key in keys)
    {
        var value = node?[key]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(value))
        {
            return value;
        }
    }

    return null;
}

string Slug(string? value)
{
    var chars = (value ?? string.Empty)
        .ToLowerInvariant()
        .Select(character => char.IsLetterOrDigit(character) ? character : '-')
        .ToArray();

    return string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
}
