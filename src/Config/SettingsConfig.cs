namespace UB3RB0T
{
    using Newtonsoft.Json;
    using Serilog;
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;
    using UB3RB0T.Config;

    /// <summary>
    /// Settings for individual servers
    /// </summary>
    public class SettingsConfig : JsonConfig<SettingsConfig>
    {
        protected override string FileName => "settingsconfig.json";

        public Uri? ManagementEndpoint { get; set; }
        public Uri? CreateEndpoint { get; set; }
        public long SinceToken { get; set; }

        public Dictionary<string, Settings> Settings { get; set; } = [];

        public override async Task OverrideAsync(Uri uri)
        {
            var config = await Utilities.GetApiResponseAsync<SettingsConfig>(uri);
            if (config != null)
            {
                foreach (var serverSetting in this.Settings)
                {
                    if (!config.Settings.ContainsKey(serverSetting.Key))
                    {
                        config.Settings.Add(serverSetting.Key, serverSetting.Value);
                    }
                }

                JsonConfig.AddOrSetInstance<SettingsConfig>(instanceKey, config);
            }
            else
            {
                Log.Error($"Config overide for {uri} was null");
            }
        }

        public static Settings GetSettings(ulong serverId)
        {
            return SettingsConfig.GetSettings(serverId.ToString());
        }

        public static Settings GetSettings(string? serverId)
        {
            if (serverId == null)
            {
                return new Settings();
            }

            if (!SettingsConfig.Instance.Settings.TryGetValue(serverId, out var settings))
            {
                settings = new Settings();
            }

            return settings;
        }

        public static void RemoveSettings(string serverId)
        {
            SettingsConfig.Instance.Settings.Remove(serverId);
        }
    }

    // TODO: Remove moderation logging functionality once Discord audit log features are complete
    [Flags]
    public enum ModOptions
    {
        Mod_LogEdit = 1,
        Mod_LogDelete = 2,
        Mod_LogUserBan = 4,
        Mod_LogUserNick = 8,
        Mod_LogUserRole = 16,
        Mod_LogUserJoin = 32,
        Mod_LogUserLeave = 64,
        Mod_LogUserJoinVoice = 128,
        Mod_LogUserLeaveVoice = 256,
        Mod_LogUserTimeout = 512,
        Mod_BotTarpAction = 1024,
    }

    public class CustomCommand
    {
        public string Command { get; set; } = string.Empty;
        public string Response { get; set; } = string.Empty;
        public bool IsExactMatch { get; set; }
        public bool IsRegex { get; set; }
        public Regex? RegexCommand { get; set; }
    }

    public class NotificationText
    {
        public NotificationType Type { get; set; }
        public string Text { get; set; } = string.Empty;
    }

    public class Settings
    {
        private List<Regex?> regexWordCensors = [];

        public ulong Id { get; set; }

        public string Greeting { get; set; } = string.Empty;
        public List<string> Greetings { get; set; } = [];
        public ulong GreetingId { get; set; }
        public string Farewell { get; set; } = string.Empty;
        public List<string> Farewells { get; set; } = [];
        public ulong FarewellId { get; set; }
        public ulong VoiceId { get; set; }
        public ulong JoinRoleId { get; set; }
        public ulong FallbackId { get; set; }

        public List<NotificationText> NotificationText = [];

        public HashSet<string> WordCensors { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> RegexCensors { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<ulong, string> SelfRoles { get; set; } = [];
        public ulong SelfRolesChannelId { get; set; }

        public HashSet<string> DisabledCommands { get; set; } = [];
        public List<CustomCommand> CustomCommands = [];
        public List<CustomCommand> RegexCustomCommands = [];
        private bool regexCustomCommandsInitialized = false;

        public string Prefix { get; set; } = ".";

        public bool Mod_ImgLimit { get; set; }
        public ulong Mod_LogId { get; set; }
        public ModOptions Mod_LogOptions { get; set; }
        public ulong BotTarpId { get; set; }
        public string BotTarpAction { get; set; } = string.Empty;
        public bool DebugMode { get; set; }

        public ulong RoleAddEmoteId { get; set; }
        public ulong RoleRemoveEmoteId { get; set; }

        public bool SasshatEnabled { get; set; }
        [JsonProperty("Fun")]
        public bool FunResponsesEnabled { get; set; }
        [JsonProperty("FunChance")]
        public int FunResponseChance { get; set; } = 100;
        [JsonProperty("UwuChance")]
        public int UwuResponseChance { get; set; } = 0;
        [JsonProperty("Repeat")]
        public bool RepeatEnabled { get; set; }
        public int RepeatCount { get; set; } = 3;
        [JsonProperty("Af")]
        public bool AprilFoolsEnabled { get; set; }
        public bool AutoTitlesEnabled { get; set; }
        public bool SeenEnabled { get; set; }
        public bool DisableMessageCleanup { get; set; }
        public bool StrictReminders { get; set; }
        public bool PreferEmbeds { get; set; }
        public NotificationType Notif_EmbedOptions { get; set; }

        public bool DisableLinkParsing { get; set; }

        public ulong PatronSponsor { get; set; } = 0;

        public bool HasFlag(ModOptions flag)
        {
            return (this.Mod_LogOptions & flag) == flag;
        }

        public bool HasFlag(NotificationType flag)
        {
            return (this.Notif_EmbedOptions & flag) == flag;
        }

        public bool IsCommandDisabled(CommandsConfig commandsConfig, string command)
        {
            if (string.IsNullOrEmpty(command))
            {
                return false;
            }

            return commandsConfig.Commands.ContainsKey(command) && this.DisabledCommands.Contains(commandsConfig.Commands[command]);
        }

        public string GetString(string stringName)
        {
            return (this.SasshatEnabled ? StringHelper.GetString($"{stringName}Nice") : null) ?? StringHelper.GetString(stringName) ?? string.Empty;
        }

        public string? TryCustomCommand(string text)
        {
            string? response = null;
            if (!this.regexCustomCommandsInitialized)
            {
                this.regexCustomCommandsInitialized = true;
                this.RegexCustomCommands = [.. this.CustomCommands.Where(c => c.IsRegex).Select(c =>
                {
                    try
                    {
                        c.RegexCommand = new Regex(c.Command, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
                        return c;
                    }
                    catch (ArgumentException)
                    {
                        // TODO: Handle logging to alert the server owner
                        Log.Warning("Custom command failure on guild {{Guild}} for {{Regex}}", this.Id, c);
                    }

                    return new();
                })];
            }

            if (this.RegexCustomCommands.Count > 0)
            {
                var matchingCommand = this.RegexCustomCommands.FirstOrDefault(r =>
                {
                    try
                    {
                        return r.RegexCommand != null && r.RegexCommand.IsMatch(text);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        // TODO: Handle logging to alert server owner
                        Log.Warning("Censor regex timeout on guild {{Guild}} for {{Regex}}", this.Id, r);
                    }

                    return false;
                });

                if (matchingCommand?.RegexCommand != null)
                {
                    if (matchingCommand.Response.Contains("$1"))
                    {
                        response = matchingCommand.RegexCommand.Replace(text, matchingCommand.Response);
                    }
                    else
                    {
                        response = matchingCommand.Response;
                    }
                }
            }

            if (response == null && this.CustomCommands.Count > 0)
            {
                response = this.CustomCommands.FirstOrDefault(c => c.IsExactMatch && c.Command == text || !c.IsExactMatch && text.IContains(c.Command))?.Response;
            }

            return response;
        }

        public bool TriggersCensor(string text, out string? offendingWord)
        {
            offendingWord = null;
            // check boring word censors first, then regex
            if (this.WordCensors.Count > 0)
            {
                var words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                offendingWord = words.FirstOrDefault(w => this.WordCensors.Contains(w, StringComparer.OrdinalIgnoreCase));

                if (!string.IsNullOrEmpty(offendingWord))
                {
                    return true;
                }
            }

            if (this.RegexCensors.Count > 0)
            {
                if (this.regexWordCensors == null)
                {
                    this.regexWordCensors = this.RegexCensors.Select(r =>
                    {
                        try
                        {
                            if (!string.IsNullOrWhiteSpace(r))
                            {
                                return new Regex(r, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));
                            }
                        }
                        catch (ArgumentException)
                        {
                            // TODO: Handle logging to alert the server owner
                            Log.Warning("Censor regex failure on guild {{Guild}} for {{Regex}}", this.Id, r);
                        }

                        return null;
                    }).ToList();
                }

                return this.regexWordCensors.Any(r =>
                {
                    try
                    {
                        return r != null && r.IsMatch(text);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        // TODO: Handle logging to alert server owner
                        Log.Warning("Censor regex timeout on guild {{Guild}} for {{Regex}}", this.Id, r);
                    }

                    return false;
                });
            }

            return false;
        }
    }
}
