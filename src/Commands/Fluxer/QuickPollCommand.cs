using Fluxer.Net;
using System.Threading.Tasks;

namespace UB3RB0T.Commands
{
    [FluxerUserPermissions(ChannelPermission.AddReactions, "RequireReactionAdd")]
    public class FluxerQuickPollCommand : QuickPollCommand, IFluxerCommand
    {
        public override string YesEmoji => "<:check:1575992049205772289>";

        public override string NoEmoji => "<:xmark:1575992077802545152>";

        public override async Task AddReaction(IBotContext context, string emoji, bool isCustom)
        {
            if (context.MessageData.FluxerMessageData is SocketMessage message)
            {
                await message.AddReactionAsync(emoji);
            }
        }

        public override bool CanUseExternalEmojis(IBotContext context)
        {
            if (context.MessageData.FluxerMessageData is SocketMessage message)
            {
                return message.Member?.GetPermissions(message.Channel).RawValue.HasFlag(ChannelPermission.UseExternalEmojis) ?? false;
            }

            return false;
        }

        public async Task<CommandResponse?> Process(IFluxerBotContext context)
        {
            if (context.MessageData.FluxerMessageData is not SocketMessage message || message.Guild?.Id == null)
            {
                return new CommandResponse { Text = "Invalid" };
            }

            return await base.Process(context);
        }
    }
}
