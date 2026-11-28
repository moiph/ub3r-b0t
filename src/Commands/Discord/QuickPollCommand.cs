namespace UB3RB0T.Commands
{
    using System.Threading.Tasks;
    using Discord;

    [BotPermissions(ChannelPermission.AddReactions, "RequireReactionAdd")]
    public class DiscordQuickPollCommand : QuickPollCommand, IDiscordCommand
    {
        public override string YesEmoji => "<:check:363764608969867274>";
        public override string NoEmoji => "<:xmark:363764632160043008>";

        public override async Task AddReaction(IBotContext context, string emoji, bool isCustom)
        {
            if (context is IDiscordBotContext discordContext && discordContext.Message != null)
            {
                await discordContext.Message.AddReactionAsync(isCustom ? Emote.Parse(emoji) : new Emoji(emoji));
            }
        }

        public override bool CanUseExternalEmojis(IBotContext context)
        {
            if (context is IDiscordBotContext discordContext)
            {
                var textChannel = discordContext.Channel as ITextChannel;
                return discordContext.CurrentUser?.GetPermissions(textChannel).Has(ChannelPermission.UseExternalEmojis) ?? false;
            }

            return false;
        }

        public async Task<CommandResponse?> Process(IDiscordBotContext context)
        {
            var guildChannel = context.GuildChannel;
            if (guildChannel == null || context.Message == null)
            {
                return null;
            }

            return await base.Process(context);
        }
    }
}
