namespace UB3RB0T.Commands
{
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;

    public abstract class QuickPollCommand : ICommand
    {
        private readonly Regex optionsRx = new("--options? #?(?<count>[0-9]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public abstract Task AddReaction(IBotContext context, string emoji, bool isCustom);
        public abstract bool CanUseExternalEmojis(IBotContext context);
        public abstract string YesEmoji { get; }
        public abstract string NoEmoji { get; }

        public async Task<CommandResponse?> Process(IBotContext context)
        { 
            var parts = context.MessageData.Content?.Split([' '], 2) ?? [];
            if (parts.Length <= 1)
            {
                return new CommandResponse { Text = "Ask a question for your poll, jeez... (add --options # to use a numbered list instead of yes/no)" };
            }

            var match = optionsRx.Match(parts[1]);
            if (match.Success && int.TryParse(match.Groups["count"].Value, out int optionCount))
            {
                if (optionCount > 10)
                {
                    return new CommandResponse { Text = "sorry i can only count to 10. math is HARD especially for computers ok?" };
                }

                for (var i = 0; i < optionCount; i++)
                {
                    var codepoint = i < 9 ? $"{(char)(49 + i)}\U000020e3" : "\U0001f51f";
                    await this.AddReaction(context, $"{codepoint}", false);
                }
            }
            else if (this.CanUseExternalEmojis(context))
            {
                await this.AddReaction(context, this.YesEmoji, true);
                await this.AddReaction(context, this.NoEmoji, true);
            }
            else
            {
                await this.AddReaction(context, "✅", false);
                await this.AddReaction(context, "❌", false);
            }

            return null;
        }
    }
}
