using System.Threading.Tasks;

namespace UB3RB0T.Commands
{
    public interface ICommand
    {
        Task<CommandResponse?> Process(IBotContext context);
    }
}
