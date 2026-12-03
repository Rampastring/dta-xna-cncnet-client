using ClientCore;
using System;

namespace DTAClient.Domain.Multiplayer.LAN
{
    public class ClientStringCommandHandler : LANClientCommandHandler
    {
        public ClientStringCommandHandler(string commandName, Action<string> action) : base(commandName)
        {
            this.action = action;
        }

        Action<string> action;

        public override bool Handle(string message)
        {
            int separatorIndex = CommandName.Length;
            if (message == null || message.Length <= separatorIndex + 1 || !message.StartsWith(CommandName, StringComparison.Ordinal))
                return false;

            // The game lobby uses the LAN data separator for return notifications.
            char separator = message[separatorIndex];
            if (separator != ' ' && separator != ProgramConstants.LAN_DATA_SEPARATOR)
                return false;

            string argument = message.Substring(separatorIndex + 1);
            if (string.IsNullOrWhiteSpace(argument))
                return false;

            action(argument);
            return true;
        }
    }
}
