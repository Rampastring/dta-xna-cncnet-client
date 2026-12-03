using System;

namespace DTAClient.DXGUI.Multiplayer.GameLobby.CommandHandlers
{
    public class IntNotificationHandler : CommandHandlerBase
    {
        public IntNotificationHandler(string commandName, Action<string, int, Action<int>> action,
            Action<int> innerAction) : base(commandName)
        {
            this.action = action;
            this.innerAction = innerAction;
        }

        Action<string, int, Action<int>> action;
        Action<int> innerAction;

        public override bool Handle(string sender, string message)
        {
            if (message == null || !message.StartsWith(CommandName + " ", StringComparison.Ordinal))
                return false;

            if (!int.TryParse(message.Substring(CommandName.Length + 1), out int value))
                return false;

            action(sender, value, innerAction);
            return true;
        }
    }
}
