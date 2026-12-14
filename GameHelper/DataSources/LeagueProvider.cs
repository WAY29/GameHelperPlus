namespace GameHelper.Data
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading.Tasks;
    using Newtonsoft.Json.Linq;

    public static class LeagueProvider
    {
        internal const string ScoutLeaguesUrl = "https://api.poe2scout.com/poe2/Leagues";
        internal const string DefaultLeague = "Conquerors of Wraeclast";
        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly object Gate = new();
        private static readonly List<string> leagues = new();
        private static bool isLoading;
        private static bool hasLoaded;

        public static IReadOnlyList<string> Leagues
        {
            get { lock (Gate) return leagues.ToArray(); }
        }

        public static bool IsLoading => isLoading;

        public static void EnsureLoaded()
        {
            lock (Gate)
            {
                if (hasLoaded || isLoading) return;
                isLoading = true;
            }

            Task.Run(LoadAsync);
        }

        public static void ForceReload()
        {
            lock (Gate)
            {
                hasLoaded = false;
                leagues.Clear();
                if (isLoading) return;
                isLoading = true;
            }

            Task.Run(LoadAsync);
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            client.DefaultRequestHeaders.Add("User-Agent", "GameHelper");
            return client;
        }

        private static async Task LoadAsync()
        {
            var fetched = new List<string>();
            try
            {
                var json = await Http.GetStringAsync(ScoutLeaguesUrl).ConfigureAwait(false);
                fetched.AddRange(ParseLeagueNames(json));
            }
            catch
            {
            }

            lock (Gate)
            {
                leagues.Clear();
                if (fetched.Count > 0)
                    leagues.AddRange(fetched);
                hasLoaded = true;
                isLoading = false;
            }
        }

        // poe2scout /poe2/Leagues is a JSON array of {Value, IsCurrent, ...}.
        // Older responses wrapped that array in {value: [...]}.
        internal static List<string> ParseLeagueNames(string json)
        {
            var names = new List<string>();
            var current = new List<string>();
            var rest = new List<string>();
            var token = JToken.Parse(json);
            if (token.Type == JTokenType.String && token.Value<string>() is { } nested)
            {
                token = JToken.Parse(nested);
            }

            var arr = token as JArray;
            if (arr == null && token is JObject root)
            {
                arr = root["value"] as JArray ?? root["Value"] as JArray;
            }

            if (arr == null)
            {
                return names;
            }

            foreach (var league in arr)
            {
                var name = league["Value"]?.ToString();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (league["IsCurrent"]?.Value<bool>() == true)
                {
                    current.Add(name);
                }
                else
                {
                    rest.Add(name);
                }
            }

            names.AddRange(current);
            names.AddRange(rest);
            return names;
        }
    }
}
