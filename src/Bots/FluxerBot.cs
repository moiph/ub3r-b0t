using Fluxer.Net;
using Fluxer.Net.Rest;
using Fluxer.Net.Voice;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UB3RB0T.Commands;
using UB3RB0T.Modules;
using UB3RB0T.Modules.FluxerModules;

namespace UB3RB0T
{
    public class FluxerBot : Bot
    {
        private sealed class LoggerForwardingSink(ILogger logger) : ILogEventSink
        {
            public void Emit(LogEvent logEvent) => logger.Write(logEvent);
        }

        public readonly FluxerClient client;
        private readonly MessageCache<ulong, ulong> botResponsesCache = new();

        private readonly Timer heartbeatTimer;
        private DateTime lastHeartbeatAck = DateTime.MinValue;

        private readonly AudioManager audioManager = new();

        private Dictionary<string, IFluxerCommand> fluxerCommands;
        private readonly Dictionary<IModule, TypeInfo> preProcessModules = [];
        private FluxerBotConfig fluxerConfig => this.Config.Fluxer!;

        public FluxerBot(int shard, int totalShards) : base(shard, totalShards)
        {
            var levelSwitch = new LoggingLevelSwitch
            {
                MinimumLevel = BotConfig.Instance.LibraryLogEventLevel
            };

            var fluxerLogger = new LoggerConfiguration()
                .MinimumLevel.ControlledBy(levelSwitch)
                .WriteTo.Sink(new LoggerForwardingSink(Log.Logger))
                .CreateLogger();

            var fluxerConfig = new FluxerConfig
            {
                RestSerilog = fluxerLogger,
                GatewaySerilog = fluxerLogger,
            };

            if (this.Config.Fluxer == null)
            {
                throw new InvalidConfigException("Fluxer configuration is missing.");
            }

            if (string.IsNullOrEmpty(this.fluxerConfig.Token))
            {
                throw new InvalidConfigException("Fluxer auth token is missing.");
            }

            this.client = new FluxerClient(this.fluxerConfig.Token, fluxerConfig);

            this.client.Gateway.MessageCreated += async data => await this.HandleMessageCreated(data);
            this.client.Gateway.MessageUpdated += async data => await this.HandleMessageUpdated(data);
            this.client.Gateway.MessageDeleted += async (channel, userId, messageId, content) => await this.HandleMessageDeleted(channel, userId, messageId, content);
            this.client.Gateway.MessageReactionAdded += async (channel, message, reaction) => await this.HandleReactionAdded(channel, message, reaction);
            this.client.Gateway.MemberJoined += async data => await this.HandleMemberJoined(data);
            this.client.Gateway.MemberLeft += async (guild, data) => await this.HandleMemberLeft(guild, data);
            this.client.Gateway.GuildJoined += async data => await this.HandleGuildJoined(data);

            this.client.Gateway.VoiceStateChanged += async (before, after) => await this.HandleVoiceStateChanged(before, after);

            this.client.Gateway.Ready += async data => 
            {
                Log.Information($"Fluxer bot shard {this.Shard} is ready.");
                this.client.Gateway.SetStatus(Status.Online);

                if (!string.IsNullOrEmpty(this.fluxerConfig.Status))
                {
                    this.client.Gateway.SetCustomStatus(this.fluxerConfig.Status);
                }
            };

            this.client.Gateway.HeartbeatAck += this.HeartbeatAck;

            this.client.Voice = new FluxerVoiceClient(this.client);

            this.heartbeatTimer = new Timer(HeartBeatTimerAsync, null, 60000, 60000 * 5);

            // TODO: config driven
            this.fluxerCommands = new Dictionary<string, IFluxerCommand>(StringComparer.OrdinalIgnoreCase)
            {
                { "admin", new FluxerAdminCommand() },
                { "debug", new FluxerDebugCommand() },
                { "voice", new FluxerVoiceJoinCommand() },
                { "dvoice", new FluxerVoiceLeaveCommand() },
                { "qp", new FluxerQuickPollCommand() },
                { "quickpoll", new FluxerQuickPollCommand() },
            };

            // TODO: config driven
            this.preProcessModules = new Dictionary<IModule, TypeInfo>
            {
                { new FluxerWordCensorModule(), typeof(FluxerWordCensorModule).GetTypeInfo() },
            };
        }

        public override BotType BotType => BotType.Fluxer;
        public override bool SupportsSettings => true;
        protected override string UserId => this.fluxerConfig.BotId.ToString();

        protected override async Task<HeartbeatData> GetHeartbeatData()
        {
            List<Guild>? guilds = null;
            try
            {
                guilds = (await this.client.Rest.GetCurrentUserGuildsAsync()).ToList();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to fetch guilds for heartbeat data");
            }

            var heartbeatData = new HeartbeatData
            {
                ServerCount = guilds?.Count ?? 0,
                ChannelCount = 0,
                VoiceChannelCount = this.client.Gateway.CurrentMembers.Count(m => m.Value.VoiceStates.Count > 0),
            };

            return heartbeatData;
        }

        protected override async Task RespondAsync(BotMessageData messageData, string text)
        {
            if (messageData.FluxerMessageData != null)
            {
                await this.RespondAsync(messageData.FluxerMessageData, text);
            }
        }

        private async Task HandleGuildJoined(SocketGuild guild)
        {
            Log.Information($"Fluxer bot joined guild {guild.Id}");
            this.TrackEvent("serverJoin");

            var defaultChannel = guild.DefaultChannel();

            // if it's a bot farm, bail out.
            await guild.DownloadMembersAsync();

            var botCount = guild.Members.Count(u => u.Value.User.IsBot);
            var botRatio = (double)botCount / guild.MemberCount;

            if (botCount > 30 && botRatio > .5)
            {
                Log.Warning($"Auto bailed on a bot farm: {guild.Name} (#{guild.Id})");

                if (defaultChannel != null)
                {
                    await defaultChannel.SendMessageAsync("https://tenor.com/view/im-out-hands-up-exit-gif-14678218");
                    Log.Information($"Sent snark to bot farm {guild.Id}");
                }
                else
                {
                    Log.Warning($"Unable to send message to default channel for bot farm {guild.Id}");
                }

                await guild.LeaveAsync();
                return;
            }

            if (defaultChannel != null)
            {
                await defaultChannel.SendMessageAsync($"(HELLO, I AM UB3R-B0T! .help for info. <@#{guild.OwnerId}> you're the kickass owner -- you can use .admin to configure some stuff. By using me you agree to these terms: https://ub3r-b0t.com/terms)");
            }

            if (this.BotApi != null)
            {
                try
                {
                    await this.BotApi.IssueRequestAsync(new BotMessageData(BotType.Fluxer) { Content = ".prune restore", Prefix = ".", Server = guild.Id.ToString() });
                }
                catch (Exception ex)
                {
                    Log.Error(ex, $"Error calling prune restore command");
                }
            }
        }

        private async Task HandleMemberJoined(SocketGuildMember data)
        {
            var guildId = data.GuildId;
            var userId = data.User.Id;
            var settings = SettingsConfig.GetSettings(guildId);

            if (settings.Greetings.Count > 0 && settings.GreetingId != 0)
            {
                var greeting = settings.Greetings.Random().Replace("%user%", data.Mention);
                greeting = greeting.Replace("%username%", $"{data}");

                greeting = Consts.ChannelRegex.Replace(greeting, new MatchEvaluator((Match chanMatch) =>
                {
                    string channelName = chanMatch.Groups[1].Value;
                    var channel = data.Guild.Channels.FirstOrDefault(c => c.Value.Type is ChannelType.GuildText && channelName.Equals(c.Value.Name, StringComparison.OrdinalIgnoreCase)).Value;
                    return channel?.Mention ?? $"#{channelName}";
                }));

                var greetingChannel = this.client.Gateway.GetChannel(settings.GreetingId) ?? data.Guild.SystemChannel;
                if (greetingChannel != null && data.Guild.CurrentMember.GetPermissions(greetingChannel).SendMessages)
                {
                    await greetingChannel.SendMessageAsync(greeting);
                }
                else
                {
                    if (settings.DebugMode)
                    {
                        Log.Verbose($"[DBGM] [guild: {guildId}] User joined, missing permissions to send greeting");
                    }
                }
            }

            if (settings.JoinRoleId != 0 && data.Guild.CurrentMember.GuildPermissions.ManageRoles)
            {
                var role = data.Guild.GetRole(settings.JoinRoleId);
                if (role != null)
                {
                    try
                    {
                        await data.AddRoleAsync(role);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, $"[guild: {guildId}] Failed to add join role {settings.JoinRoleId} to user {userId}");
                    }
                }
                else
                {
                    Log.Verbose($"[guild: {guildId}] User joined, role id {settings.JoinRoleId} not found");
                }
            }

            // mod log
            if (settings.Mod_LogId != 0 && settings.HasFlag(ModOptions.Mod_LogUserJoin))
            {
                string joinText = $"{data.Mention} ({data}) joined.";
                var channel = data.Guild.GetChannel(settings.Mod_LogId);
                if (channel != null)
                {
                    var canSendMessages = data.Guild.CurrentMember.GetPermissions(channel).SendMessages;
                    if (canSendMessages)
                    {
                        await channel.SendMessageAsync(joinText);
                    }
                    else
                    {
                        Log.Verbose($"[guild: {guildId}] User joined, missing permissions to send mod log");
                    }
                }
                else
                {
                    Log.Verbose($"[guild: {guildId}] User joined, mod log channel id {settings.Mod_LogId} not found");
                }
            }
        }

        private async Task HandleMemberLeft(SocketGuild guild, Cacheable<SocketGuildMember> member)
        {
            if (guild != null)
            {
                var settings = SettingsConfig.GetSettings(guild.Id);

                if (settings.Farewells.Count > 0 && settings.FarewellId != 0)
                {
                    var farewell = settings.Farewells.Random().Replace("%user%", member.Value?.Mention ?? member.Id.ToString());
                    farewell = farewell.Replace("%username%", $"{member.Value?.GetCurrentName() ?? member.Id.ToString()}");

                    farewell = Consts.ChannelRegex.Replace(farewell, new MatchEvaluator((Match chanMatch) =>
                    {
                        string channelName = chanMatch.Groups[1].Value;
                        var channel = guild.Channels.FirstOrDefault(c => c.Value.Type is ChannelType.GuildText && channelName.Equals(c.Value.Name, StringComparison.OrdinalIgnoreCase)).Value;
                        return channel?.Mention ?? $"#{channelName}";
                    }));

                    var farewellChannel = this.client.Gateway.GetChannel(settings.FarewellId) ?? guild.SystemChannel;
                    if (farewellChannel != null && guild.CurrentMember.GetPermissions(farewellChannel).SendMessages)
                    {
                        await farewellChannel.SendMessageAsync(farewell);
                    }
                    else
                    {
                        if (settings.DebugMode)
                        {
                            Log.Verbose($"[DBGM] [guild: {guild.Id}] User left, missing permissions to send farewell");
                        }
                    }
                }

                var guildId = guild.Id;

                // mod log
                if (settings.Mod_LogId != 0 && settings.HasFlag(ModOptions.Mod_LogUserLeave))
                {
                    string leaveText = $"{member.Value?.Mention ?? member.Id.ToString()} ({member.Value?.GetCurrentName() ?? member.Id.ToString()}) left.";
                    var channel = guild.GetChannel(settings.Mod_LogId);
                    if (channel != null)
                    {
                        var canSendMessages = guild.CurrentMember.GetPermissions(channel).SendMessages;
                        if (canSendMessages)
                        {
                            await channel.SendMessageAsync(leaveText);
                        }
                        else
                        {
                            Log.Verbose($"[guild: {guildId}] User left, missing permissions to send mod log");
                        }
                    }
                    else
                    {
                        Log.Verbose($"[guild: {guildId}] User left, mod log channel id {settings.Mod_LogId} not found");
                    }
                }
            }
        }

        private async Task HandleReactionAdded(Channel channel, Cacheable<Message> message, SocketReaction reaction)
        {
            if (reaction.UserId == this.fluxerConfig.BotId)
            {
                return;
            }

            if (channel.GuildId == null)
            {
                return;
            }

            var settings = SettingsConfig.GetSettings(channel.GuildId.Value);

            var reactionEmote = reaction.Emoji.Name;

            if (reactionEmote == "💬" || reactionEmote == "🗨️")
            {
                var reactionMessage = await this.client.Rest.GetMessageAsync(channel.Id, message.Id);
                // if the reaction already exists, don't re-process.
                if (reactionMessage == null || reactionMessage.Author.IsBot || reactionMessage.Reactions?.Any(r => (r.Emoji.Name == "💬" || r.Emoji.Name == "🗨️") && r.Count > 1) == true)
                {
                    return;
                }

                if (!string.IsNullOrEmpty(reactionMessage.Content) || reactionMessage.Attachments?.Length > 0)
                {
                    var reactionUser = await this.client.Rest.GetUserAsync(reaction.UserId);
                    await this.HandleMessageCreated(reactionMessage, reactionEmote, reactionUser);
                }
            }
            else if (reactionEmote == "🏅")
            {
                var reactionMessage = await this.client.Rest.GetMessageAsync(channel.Id, message.Id);

                if (reactionMessage == null || reactionMessage.Author.IsBot)
                {
                    return;
                }

                if (!string.IsNullOrEmpty(reactionMessage.Content))
                {
                    var reactionUser = await this.client.Rest.GetUserAsync(reaction.UserId);
                    await this.HandleMessageCreated(reactionMessage, reactionEmote, reactionUser);
                }
            }
            else if (channel.Id == settings.SelfRolesChannelId)
            {
                var mappedEmote = reaction.Emoji.Id == null ? reaction.Emoji.Name : reaction.Emoji.Id.ToString();
                ulong selfRoleId = settings.SelfRoles.FirstOrDefault(kvp => kvp.Value == mappedEmote).Key;
                bool roleChanged = false;

                if (selfRoleId != 0 && reaction.Member != null)
                {

                    if (reaction.Member.RoleIds.Contains(selfRoleId))
                    {
                        roleChanged = true;
                        await reaction.Member.RemoveRoleAsync(selfRoleId);
                    }
                    else
                    {
                        roleChanged = true;
                        await this.client.Rest.AddMemberRoleAsync(channel.GuildId.Value, reaction.Member.Id, selfRoleId);
                    }   

                    if (roleChanged)
                    {
                        var reactionMessage = await this.client.Rest.GetMessageAsync(channel.Id, message.Id);
                        if (reactionMessage != null && reaction.Emoji is Emoji emoji)
                        {
                            await reactionMessage.RemoveUserReactionAsync(emoji, reaction.Member.User);
                        }
                    }
                }
            }
        }

        private async Task HandleMessageCreated(Message message, string? reactionEmote = null, User? reactionUser = null)
        {
            try
            {
                if (message.Author.Id == this.fluxerConfig.BotId)
                {
                    return;
                }

                ulong? guildId = 0;
                var socketMessage = message as SocketMessage;
                if (socketMessage != null)
                {
                    guildId = socketMessage.Guild?.Id;
                }
                else
                {
                    guildId = this.client.Gateway.GetChannel(message.ChannelId)?.GuildId;
                }

                var guild = guildId != null ? this.client.Gateway.GetGuild(guildId.Value) : null;

                var settings = new Settings
                {
                    FunResponsesEnabled = true,
                    AutoTitlesEnabled = true,
                    PreferEmbeds = true,
                };

                if (guildId != null)
                {
                    settings = SettingsConfig.GetSettings(guildId.Value);
                }

                // check if this channel is a bot tarp. TODO: move this into a new module
                if (guild != null &&
                    reactionEmote == null && // ignore reaction processing
                    socketMessage != null && socketMessage.Channel is SocketTextChannel guildChannel &&
                    settings.BotTarpId == guildChannel.Id &&
                    socketMessage.Member is SocketGuildMember troublemaker)
                {
                    bool actionSuccess = true;
                    var action = settings.BotTarpAction;
                    bool exempted = false;

                    try
                    {
                        await message.DeleteAsync();
                    }
                    catch (Exception ex)
                    {
                        actionSuccess = false;
                        Log.Error(ex, "Failed to delete message in bot tarp channel {channel} on {guild}", guildChannel.Id, guildChannel.GuildId);
                    }

                    if (troublemaker.GuildPermissions.Administrator)
                    {
                        action = "log";
                        exempted = true;
                    }

                    try
                    {
                        switch (action)
                        {
                            case "timeout":
                                await troublemaker.SetTimeoutAsync(TimeSpan.FromMinutes(1));
                                break;
                            case "kick":
                                await troublemaker.KickAsync("Bot tarp kick");
                                break;
                            case "softban":
                                await guild.BanUserAsync(troublemaker.Id, 1, "Bot tarp softban - will be removed");
                                await guild.UnbanUserAsync(troublemaker.Id);
                                break;
                            case "ban":
                                await guild.BanUserAsync(troublemaker.Id, 1, "Bot tarp ban");
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                        actionSuccess = false;
                        Log.Error(ex, "Failed to perform bot tarp action {action}", action);
                    }

                    _ = this.SendUsageAsync(new
                    {
                        type = "bottarp",
                        action = actionSuccess ? action : "log",
                        platform = this.BotType.ToString(),
                        server = guild.Id.ToString(),
                        exempted,
                    });

                    // mod log
                    if (settings.Mod_LogId != 0 && settings.HasFlag(ModOptions.Mod_BotTarpAction))
                    {
                        string exemptedText = exempted ? " (exempted)" : string.Empty;
                        string failedText = actionSuccess ? string.Empty : " (but the action failed likely due to permissions issues!)";
                        var bottarpText = $"**{message.Author.Mention} ({message.Author})** triggered a bot tarp action: {settings.BotTarpAction}{exemptedText}{failedText}";

                        var channel = guild.GetChannel(settings.Mod_LogId);
                        if (channel != null)
                        {
                            var canSendMessages = guild.CurrentMember.GetPermissions(channel).SendMessages;
                            if (canSendMessages)
                            {
                                await channel.SendMessageAsync(bottarpText);
                            }
                            else
                            {
                                Log.Verbose($"[guild: {guildId}] User left, missing permissions to send mod log");
                            }
                        }
                        else
                        {
                            Log.Verbose($"[guild: {guildId}] User left, mod log channel id {settings.Mod_LogId} not found");
                        }
                    }
                }

                if (this.Throttler.IsThrottled(message.Author.Id.ToString(), ThrottleType.User))
                {
                    Log.Debug($"messaging throttle from user: {message.Author} on chan {message.ChannelId} server {guildId}");
                    return;
                }

                if (guildId != null && this.Throttler.IsThrottled($"{guildId}", ThrottleType.Guild))
                {
                    Log.Debug($"messaging throttle from guild: {message.Author} on chan {message.ChannelId} server {guildId}");
                    return;
                }

                Log.Debug($"Received message from {message.Author} in channel {message.ChannelId} on server {guildId}");

                var messageData = BotMessageData.Create(message, settings, guildId);
                var context = new FluxerBotContext(this.client, messageData)
                {
                    ReactionUser = reactionUser,
                    AudioManager = this.audioManager,
                };

                foreach (var (module, typeInfo) in this.preProcessModules)
                {
                    var permissionChecksPassed = await this.CheckPermissions(context, typeInfo);

                    if (!permissionChecksPassed)
                    {
                        continue;
                    }

                    var result = await module.Process(context);
                    if (result == ModuleResult.Stop)
                    {
                        return;
                    }
                }

                if (reactionEmote == "💬" || reactionEmote == "🗨️")
                {
                    string quote = string.Empty;
                    if (!string.IsNullOrEmpty(messageData.Content))
                    {
                        quote = messageData.Content.ReplaceMulti(["\"", "”", "“"], "&quot;");
                    }
                    else if (message.Attachments?.Length > 0)
                    {
                        var attachment = message.Attachments.First();
                        quote = $"IMG:{attachment.Url}";
                    }

                    if (!string.IsNullOrEmpty(quote))
                    {
                        messageData.Content = $"{settings.Prefix}quote add \"{quote}\" - userid:{message.Author.Id} {message.Author.Username}";
                        await message.AddReactionAsync("💬");
                    }
                }
                else if (reactionEmote == "🏅")
                {
                    messageData.Content = $"{settings.Prefix}rep add {message.Author.Id}";
                    messageData.UserId = reactionUser?.Id.ToString() ?? string.Empty;
                    messageData.TargetUserId = message.Author.Id.ToString();
                }

                await this.PreProcessMessage(messageData, settings);

                string command = messageData.Command ?? string.Empty;

                var commandHandled = false;
                if (this.fluxerCommands.TryGetValue(command, out IFluxerCommand? fluxerCommand))
                {
                    var typeInfo = fluxerCommand.GetType().GetTypeInfo();
                    var permissionChecksPassed = await this.CheckPermissions(context, typeInfo);

                    if (permissionChecksPassed)
                    {
                        var response = await fluxerCommand.Process(context);
                        if (!string.IsNullOrEmpty(response?.Text) || response?.Embed != null)
                        {
                            await this.RespondAsync(messageData, response.Text);
                            commandHandled = true;
                        }
                        else if (response?.IsHandled == true)
                        {
                            commandHandled = true;
                        }
                    }
                }

                if (!commandHandled)
                {
                    BotResponseData responseData = await this.ProcessMessageAsync(messageData, settings);

                    if (responseData.Embed != null)
                    {
                        await this.RespondAsync(message, string.Empty, embed: responseData.Embed.CreateFluxerEmbed());
                    }
                    else
                    {
                        foreach (string response in responseData.Responses)
                        {
                            await this.RespondAsync(message, response, bypassEdit: responseData.Responses.Count > 1);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, $"Error in HandleMessageCreated");
            }
        }
        private async Task<bool> CheckPermissions(IFluxerBotContext context, TypeInfo typeInfo)
        {
            var attributes = typeInfo.GetCustomAttributes().Where(a => a is FluxerPermissionsAttribute);
            var attributeChecksPassed = true;
            foreach (FluxerPermissionsAttribute attr in attributes)
            {   
                if (!await attr.CheckPermissions(context))
                {
                    if (!string.IsNullOrEmpty(attr.FailureString) && context.Settings.GetString(attr.FailureString) is string failureMessage)
                    {
                        await this.RespondAsync(context.MessageData, failureMessage);
                    }

                    attributeChecksPassed = false;
                }
            }

            return attributeChecksPassed;
        }

        private async Task HandleMessageUpdated(SocketMessage message)
        {
            try
            {
                if (DateTimeOffset.UtcNow.Subtract(message.CreatedAt) < TimeSpan.FromHours(1) && !string.IsNullOrEmpty(message.Content))
                {
                    await this.HandleMessageCreated(message);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, $"Error in HandleMessageUpdated");
            }
        }

        private async Task HandleMessageDeleted(Channel channel, ulong? userId, ulong messageId, string? content)
        {
            try
            {
                if (messageId == 0 || channel == null)
                {
                    return;
                }

                var botMessageId = this.botResponsesCache.Remove(messageId);
                if (botMessageId != 0)
                {
                    await this.client.Rest.DeleteMessageAsync(channel.Id, botMessageId);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, $"Error in HandleMessageDeleted");
            }
        }

        private async Task HandleVoiceStateChanged(SocketVoiceState? voiceStateBefore, SocketVoiceState voiceStateAfter)
        {
            var guild = voiceStateBefore?.Guild ?? voiceStateAfter.Guild;
            var member = voiceStateBefore?.Member ?? voiceStateAfter.Member;
            if (guild != null && member != null)
            { 
                if (!member.User.IsBot)
                {
                    var botVoiceStates = voiceStateAfter.Guild?.CurrentMember.VoiceStates;
                    if (botVoiceStates != null && botVoiceStates.Count > 0)
                    {
                        if (voiceStateAfter.Channel != null && botVoiceStates.Any(c => c.Value.ChannelId == voiceStateAfter.ChannelId) && voiceStateBefore?.Channel != voiceStateAfter.Channel)
                        {
                            // wait a moment to account for possible connection delay.
                            await Task.Delay(1000);
                            await this.audioManager.SendAudioAsync(member.GuildId, member.Id, VoicePhraseType.UserJoin);
                        }
                        else if (voiceStateBefore?.Channel != null && botVoiceStates.Any(c => c.Value.ChannelId == voiceStateBefore.ChannelId) && voiceStateBefore.Channel != voiceStateAfter.Channel)
                        {
                            await this.audioManager.SendAudioAsync(member.GuildId, member.Id, VoicePhraseType.UserLeave);
                        }
                    }
                }

                // mod logging
                var settings = SettingsConfig.GetSettings(guild.Id);
                if (settings.Mod_LogId != 0)
                {
                    var channel = guild.GetChannel(settings.Mod_LogId);
                    if (channel != null)
                    {
                        var canSendMessages = guild.CurrentMember.GetPermissions(channel).SendMessages;
                        if (canSendMessages)
                        {
                            var msg = string.Empty;

                            if (settings.HasFlag(ModOptions.Mod_LogUserLeaveVoice) && voiceStateBefore?.ChannelId != null && voiceStateBefore.ChannelId != voiceStateAfter.ChannelId)
                            {
                                msg = $"{member.Mention} ({member}) left voice channel <#{voiceStateBefore.ChannelId}>";
                            }

                            if (settings.HasFlag(ModOptions.Mod_LogUserJoinVoice) && voiceStateAfter.ChannelId != null && voiceStateAfter.ChannelId != voiceStateBefore?.ChannelId)
                            {
                                if (string.IsNullOrEmpty(msg))
                                {
                                    msg = $"{member.Mention} ({member}) joined voice channel <#{voiceStateAfter.ChannelId}>";
                                }
                                else
                                {
                                    msg += $" and joined voice channel <#{voiceStateAfter.ChannelId}>";
                                }
                            }

                            var allowedMentions = new AllowedMentionsRequest { Users = [] };
                            await channel.SendMessageAsync(msg, allowedMentions: allowedMentions);
                        }
                        else
                        {
                            Log.Verbose($"[guild: {voiceStateAfter.GuildId}] User voice state change, missing permissions to send mod log");
                        }
                    }
                    else
                    {
                        Log.Verbose($"[guild: {voiceStateAfter.GuildId}] User voice state change, mod log channel id {settings.Mod_LogId} not found");
                    }
                }
            }
        }

        private async Task RespondAsync(IMessage messageData, string text, bool bypassEdit = false, EmbedRequest? embed = null)
        {
            this.TrackEvent("messageSent");
            List<EmbedRequest>? embeds = null;
            if (embed != null)
            {
                embeds = [embed];
            }

            var message = new MessageRequest
            {
                MessageReference = new MessageReferenceRequest
                {
                    MessageId = messageData.Id,
                    ChannelId = messageData.ChannelId,
                },
                Content = text,
            };

            if (!bypassEdit && this.botResponsesCache.Get(messageData.Id) is ulong oldMessageId && oldMessageId != 0)
            {
                try
                {
                    var oldMessage = await this.client.Rest.GetMessageAsync(messageData.ChannelId, oldMessageId);

                    if (oldMessage != null)
                    {
                        List<EmbedRequest>? editEmbeds = null;
                        if (embed != null)
                        {
                            var embedRequest = new EmbedRequest
                            {
                                Title = embed?.Title,
                                Description = embed?.Description,
                                Url = embed?.Url,
                                Color = embed?.Color,
                                Author = embed?.Author != null ? new EmbedAuthorRequest
                                {
                                    Name = embed.Author.Name,
                                    Url = embed.Author.Url,
                                    IconUrl = embed.Author.IconUrl,
                                } : null,
                                Image = embed?.Image != null ? new EmbedMediaRequest
                                {
                                    Url = embed.Image.Url,
                                } : null,
                                Thumbnail = embed?.Thumbnail != null ? new EmbedMediaRequest
                                {
                                    Url = embed.Thumbnail.Url,
                                } : null,
                                Footer = embed?.Footer != null ? new EmbedFooterRequest
                                {
                                    Text = embed.Footer.Text,
                                    IconUrl = embed.Footer.IconUrl,
                                } : null,
                                Fields = embed?.Fields?.Select(f => new EmbedFieldRequest
                                {
                                    Name = f.Name,
                                    Value = f.Value,
                                    IsInline = f.IsInline,
                                }).ToArray(),
                            };

                            editEmbeds = [embedRequest];
                        }

                        await this.client.Rest.EditMessageAsync(oldMessage.ChannelId, oldMessageId, message.Content, editEmbeds);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, $"Failed to fetch old message for edit, it may have already been deleted");
                }
            }

            var sentMessage = await this.client.Rest.SendMessageAsync(messageData.ChannelId, message.Content, embeds, message.MessageReference);

            this.botResponsesCache.Add(messageData.Id, sentMessage.Id);
        }

        protected override async Task<bool> SendNotification(NotificationData notification)
        {
            if (!ulong.TryParse(notification.Server, out var guildId) || this.client.Gateway.GetGuild(guildId) is not SocketGuild guild)
            {
                return false;
            }

            var settings = SettingsConfig.GetSettings(guildId);

            string extraText = string.Empty;
            string hint = "fix it in the admin panel";
            ulong.TryParse(notification.Channel, out var channelId);

            // original -> fallback -> default
            var channelToUse = guild.GetChannel(channelId);
            if (channelToUse == null || !guild.CurrentMember.GetPermissions(channelToUse).SendMessages)
            {
                channelToUse = guild.GetChannel(settings.FallbackId);
                extraText = $" [Note: the channel configured is missing or inaccessible; {hint}]";
            }

            if (channelToUse == null || !guild.CurrentMember.GetPermissions(channelToUse).SendMessages)
            {
                channelToUse = guild.DefaultChannel();
                if (settings.FallbackId != 0)
                {
                    extraText += $" [Note: the fallback channel is missing or inaccessible]";
                }
            }

            // can't access fallback or default channels, abandon all hope
            if (channelToUse == null)
            {
                return true;
            }

            Message? originalMessage = null;
            // only fetch original message if we're able to access the original channel
            if (channelId == channelToUse.Id && !string.IsNullOrEmpty(notification.MessageId) && ulong.TryParse(notification.MessageId, out var messageId))
            {
                try
                {
                    originalMessage = await this.client.Rest.GetMessageAsync(channelId, messageId);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Failed to fetch notification original message");
                }
            }

            var embeds = notification.Embed == null ? null : new List<EmbedRequest> { notification.Embed.CreateFluxerEmbed() };

            var message = new MessageRequest
            {
                Content = $"{notification.Text}{extraText}",
                MessageReference = originalMessage != null ? new MessageReferenceRequest
                {
                    MessageId = originalMessage.Id,
                    ChannelId = originalMessage.ChannelId,
                } : null,
            };

            await this.client.Rest.SendMessageAsync(channelToUse.Id, notification.Embed == null ? message.Content : string.Empty, embeds, reference: message.MessageReference);

            return true;
        }

        protected override async Task StartAsyncInternal()
        {
            var gatewayConfig = new FluxerGatewayConfig
            {
                IgnoredEvents = ["PRESENCE_UPDATE", "TYPING_START"]
            };

            await this.client.Gateway.ConnectAsync(gatewayConfig);
        }

        protected override Task StopAsyncInternal(bool unexpected)
        {
            this.client.Gateway.Dispose();
            return Task.CompletedTask;
        }

        private void HeartbeatAck()
        {
            Log.Debug("Received heartbeat ACK from Fluxer");
            lastHeartbeatAck = DateTime.UtcNow;
        }

        private async void HeartBeatTimerAsync(object? state)
        {
            if (DateTime.UtcNow.Subtract(lastHeartbeatAck) > TimeSpan.FromMinutes(10))
            {
                Log.Warning("No heartbeat ACK received from Fluxer in the last 10 minutes, reconnecting...");

                try
                {
                    if (this.Config.AlertEndpoint != null)
                    {
                        string messageContent = $"\U0001F501 {this.BotType} triggered automatic restart due to inactivity";
                        try
                        {
                            await this.Config.AlertEndpoint.PostJsonAsync(new { content = messageContent });
                        }
                        catch (Exception ex)
                        {
                            Log.Error(ex, "Failed to send alert message to endpoint");
                        }
                    }

                    lastHeartbeatAck = DateTime.UtcNow;
                    await this.client.Gateway.ConnectAsync();
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Error while reconnecting to Fluxer");
                }
            }
            else
            {
                Log.Debug("Heartbeat ACK received recently, no need to reconnect");
            }
        }
    }
}
