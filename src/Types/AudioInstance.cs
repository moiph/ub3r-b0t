namespace UB3RB0T
{
    using Discord;
    using Discord.Audio;
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    public class AudioInstance : IDisposable
    {
        internal bool isDisposed;

        internal readonly SemaphoreSlim streamLock = new SemaphoreSlim(1, 1);

        public Dictionary<ulong, AudioUserState> Users { get; } = [];
        public ulong GuildId { get; set; }
        public BotType BotType { get; set; }
        public IVoiceChannel? DiscordVoiceChannel { get; set; }
        public IAudioClient? DiscordAudioClient { get; set; }
        public Fluxer.Net.SocketVoiceChannel? FluxerVoiceChannel { get; set; }
        public Fluxer.Net.IAudioClient? FluxerAudioClient { get; set; }
        public Stream? Stream { get; set; }
        public bool SentJoinGreeting { get; set; }
        public bool AllowReconnect { get; set; }
        public DateTime DisconnectedTime { get; set; }

        public bool IsConnected => this.BotType == BotType.Discord ? 
            this.DiscordAudioClient?.ConnectionState == ConnectionState.Connected : 
            this.FluxerAudioClient?.IsConnected == true;

        public async Task<int> GetUserCountAsync()
        {
            if (this.BotType == BotType.Discord)
            {
                if (this.DiscordVoiceChannel == null)
                {
                    return 0;
                }

                return (await this.DiscordVoiceChannel.GetUsersAsync().FlattenAsync()).Count(u => !u.IsBot);
            }

            if (this.BotType == BotType.Fluxer)
            {
                if (this.FluxerVoiceChannel == null)
                {
                    return 0;
                }

                return this.FluxerVoiceChannel.VoiceStates.Count(v => v.Value?.Member?.User.IsBot == false);
            }

            return 0;
        }

        public void Dispose()
        {
            this.Dispose(true);
        }

        protected virtual void Dispose(bool isDisposing)
        {
            if (!this.isDisposed)
            {
                this.isDisposed = true;

                // wait up to 5 seconds in case we're already flushing a stream.
                this.streamLock.Wait(5000);

                this.Stream?.Dispose();
                this.Stream = null;
                // Seems to be an issue in Discord.Net.WebSockets.DefaultWebSocketClient.DisconnectAsync on disposing SemaphoreSlim;
                // need to investigate further.
                // this.AudioClient?.Dispose();
                this.DiscordAudioClient?.StopAsync();
                this.FluxerAudioClient?.DisposeAsync();
                this.streamLock.Release();
                this.streamLock.Dispose();
            }
        }
    }
}