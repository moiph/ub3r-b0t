namespace UB3RB0T.Commands
{
    using global::Fluxer.Net;
    using Serilog;
    using System;
    using System.Linq;
    using System.Threading.Tasks;

    internal class FluxerVoiceJoinCommand : IFluxerCommand
    {
        public Task<CommandResponse?> Process(IFluxerBotContext context)
        {
            if (context.MessageData.FluxerMessageData is not SocketMessage message || message.Guild?.Id == null)
            {
                return Task.FromResult<CommandResponse?>(new CommandResponse { Text = "Invalid" });
            }

            var voiceState = message.Member?.VoiceStates.FirstOrDefault().Value;
            if (voiceState?.Guild == null || voiceState.Channel is not SocketVoiceChannel voiceChannel)
            {
                return Task.FromResult<CommandResponse?>(new CommandResponse { Text = "Join a voice channel first" });
            }

            if (context.AudioManager == null)
            {
                return Task.FromResult<CommandResponse?>(new CommandResponse { Text = "Audio is not available" });
            }

            Task.Run(async () =>
            {
                try
                {
                    Log.Information($"{{Indicator}} Joining audio on guild {voiceState.Guild.Id}", "[audio]");
                    if (await context.AudioManager.JoinAudioAsync(voiceChannel, allowReconnect: false))
                    {
                        await message.Channel.SendMessageAsync($"[Joined <#{voiceState.ChannelId}>]");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Failure in voice join command");
                }
            }).Forget();

            return Task.FromResult<CommandResponse?>(new CommandResponse { IsHandled = true });
        }
    }
}
