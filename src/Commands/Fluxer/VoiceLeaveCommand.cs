namespace UB3RB0T.Commands
{
    using global::Fluxer.Net;
    using Serilog;
    using System;
    using System.Linq;
    using System.Threading.Tasks;

    internal class FluxerVoiceLeaveCommand : IFluxerCommand
    {
        public Task<CommandResponse?> Process(IFluxerBotContext context)
        {
            if (context.MessageData.FluxerMessageData is not SocketMessage message || message.Guild?.Id == null)
            {
                return Task.FromResult<CommandResponse?>(new CommandResponse { Text = "Invalid" });
            }

            if (context.AudioManager == null)
            {
                return Task.FromResult<CommandResponse?>(new CommandResponse { Text = "Audio is not available" });
            }

            var currentUserVoiceState = message.Guild.CurrentMember.VoiceStates.First().Value;
            if (currentUserVoiceState?.Guild != null && currentUserVoiceState.Channel is SocketVoiceChannel voiceChannel)
            {
                Task.Run(async () =>
                {
                    try
                    {
                        Log.Information($"{{Indicator}} Leaving audio on guild {voiceChannel.Guild.Id}", "[audio]");
                        await context.AudioManager.LeaveAudioAsync(voiceChannel.Guild.Id);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Failure in voice leave command");
                    }
                }).Forget();
            }

            return Task.FromResult<CommandResponse?>(new CommandResponse { IsHandled = true });
        }
    }
}
