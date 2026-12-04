using ClientCore;
using ClientCore.CnCNet5;
using ClientGUI;
using DTAClient.Domain;
using DTAClient.Domain.Multiplayer;
using DTAClient.Domain.Multiplayer.CnCNet;
using DTAClient.DXGUI.Generic;
using DTAClient.DXGUI.Multiplayer.CnCNet;
using DTAClient.DXGUI.Multiplayer.GameLobby.CommandHandlers;
using DTAClient.Online;
using DTAClient.Online.EventArguments;
using Microsoft.Xna.Framework;
using Rampastring.Tools;
using Rampastring.XNAUI;
using Rampastring.XNAUI.XNAControls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DTAClient.DXGUI.Multiplayer.GameLobby
{
    public partial class CnCNetGameLobby : MultiplayerGameLobby
    {
        private const int HUMAN_PLAYER_OPTIONS_LENGTH = 3;
        private const int AI_PLAYER_OPTIONS_LENGTH = 2;

        private const double GAME_BROADCAST_INTERVAL = 30.0;
        private const double GAME_BROADCAST_ACCELERATION = 10.0;
        private const double INITIAL_GAME_BROADCAST_DELAY = 10.0;

        private static readonly Color ERROR_MESSAGE_COLOR = Color.Yellow;

        private const string MAP_SHARING_FAIL_MESSAGE = "MAPFAIL";
        private const string MAP_SHARING_DOWNLOAD_REQUEST = "MAPOK";
        private const string MAP_SHARING_UPLOAD_REQUEST = "MAPREQ";
        private const string MAP_SHARING_DISABLED_MESSAGE = "MAPSDISABLED";
        private const string CHEAT_DETECTED_MESSAGE = "CD";
        private const string DICE_ROLL_MESSAGE = "DR";
        private const string CHANGE_TUNNEL_SERVER_MESSAGE = "CHTNL";
        private const string FMVS_HASH_MESSAGE = "CCHSH";
        private const string FMVS_NOT_INSTALLED_NOTIFICATION = "FMVSNO";
        private const string FMV_HASH_MISMATCH_NOTIFICATION = "CCHSHMM";
        private const string SWITCH_TO_LOAD_GAME_MESSAGE = "LOADGAME";

        public CnCNetGameLobby(WindowManager windowManager, string iniName,
            TopBar topBar, List<GameMode> GameModes, CnCNetManager connectionManager,
            TunnelHandler tunnelHandler, GameCollection gameCollection, CnCNetUserData cncnetUserData, MapLoader mapLoader, DiscordHandler discordHandler) : 
            base(windowManager, iniName, topBar, GameModes, mapLoader, discordHandler)
        {
            this.connectionManager = connectionManager;
            localGame = ClientConfiguration.Instance.LocalGame;
            this.tunnelHandler = tunnelHandler;
            tunnelSession = new V3LobbySession(tunnelHandler, windowManager, () => Players, () => channel,
                () => IsHost, AddNotice, UpdatePlayerPingIndicator);
            this.gameCollection = gameCollection;
            this.cncnetUserData = cncnetUserData;

            ctcpCommandHandlers = new CommandHandlerBase[]
            {
                new IntCommandHandler("OR", new Action<string, int>(HandleOptionsRequest)),
                new IntCommandHandler("R", new Action<string, int>(HandleReadyRequest)),
                new StringCommandHandler("PO", new Action<string, string>(ApplyPlayerOptions)),
                new StringCommandHandler("GO", new Action<string, string>(ApplyGameOptions)),
                new StringCommandHandler("START", new Action<string, string>(NonHostLaunchGame)),
                new NotificationHandler("AISPECS", HandleNotification, AISpectatorsNotification),
                new NotificationHandler("GETREADY", HandleNotification, GetReadyNotification),
                new NotificationHandler("INSFSPLRS", HandleNotification, InsufficientPlayersNotification),
                new NotificationHandler("TMPLRS", HandleNotification, TooManyPlayersNotification),
                new NotificationHandler(FMVS_NOT_INSTALLED_NOTIFICATION, HandleNotification, FMVNotInstalledNotification),
                new NotificationHandler(FMV_HASH_MISMATCH_NOTIFICATION, HandleNotification, FMVHashMismatchNotification),
                new NotificationHandler("CLRS", HandleNotification, SharedColorsNotification),
                new NotificationHandler("SLOC", HandleNotification, SharedStartingLocationNotification),
                new NotificationHandler("LCKGME", HandleNotification, LockGameNotification),
                new IntNotificationHandler("NVRFY", HandleIntNotification, NotVerifiedNotification),
                new IntNotificationHandler("INGM", HandleIntNotification, StillInGameNotification),
                new StringCommandHandler(MAP_SHARING_UPLOAD_REQUEST, HandleMapUploadRequest),
                new StringCommandHandler(MAP_SHARING_FAIL_MESSAGE, HandleMapTransferFailMessage),
                new StringCommandHandler(MAP_SHARING_DOWNLOAD_REQUEST, HandleMapDownloadRequest),
                new NoParamCommandHandler(MAP_SHARING_DISABLED_MESSAGE, HandleMapSharingBlockedMessage),
                new NoParamCommandHandler("RETURN", ReturnNotification),
                new IntCommandHandler("TNLPNG", HandleTunnelPing),
                new StringCommandHandler(FMVS_HASH_MESSAGE, HandleFMVHashMessage),
                new StringCommandHandler("FHSH", FileHashNotification),
                new StringCommandHandler("MM", CheaterNotification),
                new StringCommandHandler(DICE_ROLL_MESSAGE, HandleDiceRollResult),
                new NoParamCommandHandler(CHEAT_DETECTED_MESSAGE, HandleCheatDetectedMessage),
                new StringCommandHandler("STARTV3", NonHostLaunchGameV3),
                new StringCommandHandler(TunnelNegotiationCommands.NegotiationReport, tunnelSession.HandleReport),
                new NoParamCommandHandler(TunnelNegotiationCommands.RenegotiateAll, sender => tunnelSession.HandleRenegotiate(sender, hostName)),
                new StringCommandHandler(CHANGE_TUNNEL_SERVER_MESSAGE, HandleTunnelServerChangeMessage),
                new NoParamCommandHandler(SWITCH_TO_LOAD_GAME_MESSAGE, HandleSwitchToLoadGameMessage),
            };

            MapSharer.MapDownloadFailed += MapSharer_MapDownloadFailed;
            MapSharer.MapDownloadComplete += MapSharer_MapDownloadComplete;
            MapSharer.MapUploadFailed += MapSharer_MapUploadFailed;
            MapSharer.MapUploadComplete += MapSharer_MapUploadComplete;

            AddChatBoxCommand(new ChatBoxCommand("TUNNELINFO",
                "View tunnel server information", false, PrintTunnelServerInformation));
            AddChatBoxCommand(new ChatBoxCommand("NEGSTATUS",
                "Toggle the tunnel negotiation status display", false, ToggleNegotiationStatus));
            AddChatBoxCommand(new ChatBoxCommand("NS",
                "Shorthand for /NEGSTATUS", false, ToggleNegotiationStatus));
            AddChatBoxCommand(new ChatBoxCommand("CHANGETUNNEL",
                "Change the used CnCNet tunnel server (game host only)",
                true, (s) => ShowTunnelSelectionWindow("Select tunnel server:")));
            AddChatBoxCommand(new ChatBoxCommand("LOADGAME",
                "Switch to saved game loading lobby (game host only)",
                true, (s) => InitiateSwitchToLoadingLobby()));
        }

        public event EventHandler GameLeft;
        public event EventHandler<SwitchLobbyEventArgs> SwitchToGameLoadingLobby;

        private readonly V3LobbySession tunnelSession;
        private TunnelHandler tunnelHandler;
        private TunnelSelectionWindow tunnelSelectionWindow;
        private XNAClientButton btnChangeTunnel;
        private XNAClientButton btnLoadGame;

        private Channel channel;
        private CnCNetManager connectionManager;
        private string localGame;

        private GameCollection gameCollection;
        private CnCNetUserData cncnetUserData;

        private string hostName;

        private CommandHandlerBase[] ctcpCommandHandlers;

        private IRCColor chatColor;

        private XNATimerControl gameBroadcastTimer;

        private int playerLimit;

        private bool closed = false;

        private bool isCustomPassword = false;

        private string gameFilesHash;

        private enum MapDownloadState
        {
            None,
            AwaitingConfirmation,
            Downloading,
            WaitingForUpload,
            Retrying,
            Failed
        }

        private enum HostMapUploadState
        {
            Unknown,
            Available,
            Failed
        }

        private readonly HashSet<string> attemptedMapUploads = new HashSet<string>();
        private MapDownloadState mapDownloadState;
        private HostMapUploadState hostMapUploadState;

        private MapSharingConfirmationPanel mapSharingConfirmationPanel;

        /// <summary>
        /// The SHA1 of the latest selected map.
        /// Used for map sharing.
        /// </summary>
        private string lastMapSHA1;

        /// <summary>
        /// The game mode of the latest selected map.
        /// Used for map sharing.
        /// </summary>
        private string lastGameMode;

        public override void Initialize()
        {
            IniNameOverride = nameof(CnCNetGameLobby);
            base.Initialize();

            btnChangeTunnel = FindChild<XNAClientButton>(nameof(btnChangeTunnel));
            btnChangeTunnel.LeftClick += BtnChangeTunnel_LeftClick;

            btnLoadGame = FindChild<XNAClientButton>(nameof(btnLoadGame), true);
            if (btnLoadGame != null)
                btnLoadGame.LeftClick += BtnSwitchLobby_LeftClick;

            InitializeNegotiationStatusPanel();

            gameBroadcastTimer = new XNATimerControl(WindowManager);
            gameBroadcastTimer.AutoReset = true;
            gameBroadcastTimer.Interval = TimeSpan.FromSeconds(GAME_BROADCAST_INTERVAL);
            gameBroadcastTimer.Enabled = false;
            gameBroadcastTimer.TimeElapsed += GameBroadcastTimer_TimeElapsed;

            tunnelSelectionWindow = new TunnelSelectionWindow(WindowManager, tunnelHandler);
            tunnelSelectionWindow.Initialize();
            tunnelSelectionWindow.DrawOrder = 1;
            tunnelSelectionWindow.UpdateOrder = 1;
            DarkeningPanel.AddAndInitializeWithControl(WindowManager, tunnelSelectionWindow);
            tunnelSelectionWindow.CenterOnParent();
            tunnelSelectionWindow.Disable();
            tunnelSelectionWindow.TunnelSelected += TunnelSelectionWindow_TunnelSelected;
            AddChatBoxCommand(new ChatBoxCommand("RENEGOTIATE", "Retry all V3 connections (host only)",
                true, s => tunnelSession.Renegotiate()));

            mapSharingConfirmationPanel = new MapSharingConfirmationPanel(WindowManager);
            MapPreviewBox.AddChild(mapSharingConfirmationPanel);
            mapSharingConfirmationPanel.MapDownloadConfirmed += MapSharingConfirmationPanel_MapDownloadConfirmed;

            WindowManager.AddAndInitializeControl(gameBroadcastTimer);

            PostInitialize();
        }

        private void BtnSwitchLobby_LeftClick(object sender, EventArgs e) => InitiateSwitchToLoadingLobby();

        private void BtnChangeTunnel_LeftClick(object sender, EventArgs e) => ShowTunnelSelectionWindow("Select tunnel server:");

        private void GameBroadcastTimer_TimeElapsed(object sender, EventArgs e) => BroadcastGame();

        public void SetUp(Channel channel, bool isHost, int playerLimit, 
            CnCNetTunnel tunnel, string hostName, bool isCustomPassword)
        {
            this.channel = channel;
            channel.MessageAdded += Channel_MessageAdded;
            channel.CTCPReceived += Channel_CTCPReceived;
            channel.UserKicked += Channel_UserKicked;
            channel.UserQuitIRC += Channel_UserQuitIRC;
            channel.UserLeft += Channel_UserLeft;
            channel.UserAdded += Channel_UserAdded;
            channel.UserNameChanged += Channel_UserNameChanged;
            channel.UserListReceived += Channel_UserListReceived;

            CustomComponentHandler.Instance.CustomComponentModified += CustomComponentHandler_CustomComponentModified;

            this.hostName = hostName;
            this.playerLimit = playerLimit;
            this.isCustomPassword = isCustomPassword;

            if (isHost)
            {
                RandomSeed = new Random().Next();
                RefreshMapSelectionUI();
                btnChangeTunnel.Enable();

                if (btnLoadGame != null)
                    btnLoadGame.Enable();
            }
            else
            {
                channel.ChannelModesChanged += Channel_ChannelModesChanged;
                AIPlayers.Clear();
                btnChangeTunnel.Disable();

                if (btnLoadGame != null)
                    btnLoadGame.Disable();
            }

            tunnelHandler.CurrentTunnel = tunnel;
            tunnelHandler.CurrentTunnelPinged += TunnelHandler_CurrentTunnelPinged;

            connectionManager.ConnectionLost += ConnectionManager_ConnectionLost;
            connectionManager.Disconnected += ConnectionManager_Disconnected;

            Refresh(isHost);
            tunnelSession.UpdatePlayers();
        }

        /// <summary>
        /// Sets up the lobby from an existing game loading lobby channel (channel handoff).
        /// The channel is already joined and has users present.
        /// </summary>
        public void SetUpFromGameLoadingLobby(Channel channel, bool isHost, CnCNetTunnel tunnel,
            string hostName, int playerLimit, string oldPassword, string newPassword, bool isCustomPassword)
        {
            this.channel = channel;
            channel.MessageAdded += Channel_MessageAdded;
            channel.CTCPReceived += Channel_CTCPReceived;
            channel.UserKicked += Channel_UserKicked;
            channel.UserQuitIRC += Channel_UserQuitIRC;
            channel.UserLeft += Channel_UserLeft;
            channel.UserAdded += Channel_UserAdded;
            channel.UserNameChanged += Channel_UserNameChanged;
            channel.UserListReceived += Channel_UserListReceived;

            CustomComponentHandler.Instance.CustomComponentModified += CustomComponentHandler_CustomComponentModified;

            if (isCustomPassword && string.IsNullOrEmpty(newPassword))
            {
                throw new ArgumentException("A game cannot have an empty custom password!");
            }

            this.hostName = hostName;
            this.playerLimit = playerLimit;
            this.isCustomPassword = isCustomPassword;

            if (isHost)
            {
                RandomSeed = new Random().Next();
                RefreshMapSelectionUI();
                btnChangeTunnel.Enable();
                if (btnLoadGame != null)
                    btnLoadGame.Enable();

                while (Players.Count + AIPlayers.Count > MAX_PLAYER_COUNT)
                {
                    AIPlayers.RemoveAt(AIPlayers.Count - 1);
                }
            }
            else
            {
                channel.ChannelModesChanged += Channel_ChannelModesChanged;
                AIPlayers.Clear();
                btnChangeTunnel.Disable();
                if (btnLoadGame != null)
                    btnLoadGame.Disable();
            }

            tunnelHandler.CurrentTunnel = tunnel;
            tunnelHandler.CurrentTunnelPinged += TunnelHandler_CurrentTunnelPinged;

            connectionManager.ConnectionLost += ConnectionManager_ConnectionLost;
            connectionManager.Disconnected += ConnectionManager_Disconnected;

            Refresh(isHost);
            tunnelSession.UpdatePlayers();

            // Populate Players from the existing channel user list
            channel.Users.DoForAllUsers(user =>
            {
                PlayerInfo pInfo = new PlayerInfo(user.IRCUser.Name);
                Players.Add(pInfo);
            });

            CopyPlayerDataToUI();

            tunnelSession.UpdatePlayers();

            // Perform OnJoined-equivalent actions
            FileHashCalculator fhc = new FileHashCalculator();
            fhc.CalculateHashes(GameModes);

            gameFilesHash = fhc.GetCompleteHash();

            if (isHost)
            {
                Players[0].Ready = true;

                gameBroadcastTimer.Enabled = true;
                gameBroadcastTimer.Start();
                gameBroadcastTimer.SetTime(TimeSpan.FromSeconds(INITIAL_GAME_BROADCAST_DELAY));

                if (isCustomPassword)
                    channel.Password = newPassword;
                else
                    channel.Password = Helpers.AutogenerateChannelPassword(channel.ChannelName, channel.UIName);

                SetChannelModes(oldPassword);

                OnGameOptionChanged();
                BroadcastPlayerOptions();

                if (Players.Count < playerLimit)
                    UnlockGame(true);
            }
            else
            {
                channel.SendCTCPMessage("FHSH " + gameFilesHash, QueuedMessageType.SYSTEM_MESSAGE, 10);
            }

            TopBar.AddPrimarySwitchable(this);
            TopBar.SwitchToPrimary();
            WindowManager.SelectedControl = tbChatInput;
            ResetAutoReadyCheckbox();
            UpdatePing();
            UpdateFMVsHash();
            UpdateDiscordPresence(true);
        }

        private void CustomComponentHandler_CustomComponentModified(object sender, CustomComponentModifiedEventArgs e)
        {
            if (e.CustomComponentName == TD_FMVS_CUSTOM_COMPONENT || e.CustomComponentName == RA_FMVS_CUSTOM_COMPONENT)
            {
                if (IsHost)
                    Players[0].FMVHashes[GetFMVsComponentIndex(e.CustomComponentName)] = GetFMVsHash(e.CustomComponentName);
                else
                    UpdateFMVsHash();
            }
        }

        private void TunnelHandler_CurrentTunnelPinged(object sender, EventArgs e) => UpdatePing();

        public void OnJoined()
        {
            FileHashCalculator fhc = new FileHashCalculator();
            fhc.CalculateHashes(GameModes);

            gameFilesHash = fhc.GetCompleteHash();

            if (IsHost)
            {
                SetChannelModes(null);

                connectionManager.SendCustomMessage(new QueuedMessage(
                    string.Format("TOPIC {0} :{1}", channel.ChannelName,
                    ProgramConstants.CNCNET_PROTOCOL_REVISION + ";" + localGame.ToLower()),
                    QueuedMessageType.SYSTEM_MESSAGE, 50));

                gameBroadcastTimer.Enabled = true;
                gameBroadcastTimer.Start();
                gameBroadcastTimer.SetTime(TimeSpan.FromSeconds(INITIAL_GAME_BROADCAST_DELAY));
            }
            else
            {
                channel.SendCTCPMessage("FHSH " + gameFilesHash, QueuedMessageType.SYSTEM_MESSAGE, 10);
            }

            TopBar.AddPrimarySwitchable(this);
            TopBar.SwitchToPrimary();
            WindowManager.SelectedControl = tbChatInput;
            ResetAutoReadyCheckbox();
            UpdatePing();
            UpdateFMVsHash();
            UpdateDiscordPresence(true);
        }

        public void SetChannelModes(string oldPassword)
        {
            if (!IsHost)
                throw new Exception("Cannot set channel modes when not the host.");

            if (oldPassword != null && channel.Password != oldPassword)
            {
                // GameSurge requires that we remove our old password first
                connectionManager.SendCustomMessage(new QueuedMessage(
                    string.Format("MODE {0} -k {1}", channel.ChannelName, oldPassword),
                    QueuedMessageType.SYSTEM_MESSAGE, 51));
            }

            connectionManager.SendCustomMessage(new QueuedMessage(
                string.Format("MODE {0} +klnNs {1} {2}", channel.ChannelName,
                channel.Password, playerLimit),
                QueuedMessageType.SYSTEM_MESSAGE, 50));
        }

        private void UpdatePing()
        {
            if (tunnelHandler.CurrentTunnel == null)
                return;

            channel.SendCTCPMessage("TNLPNG " + tunnelHandler.CurrentTunnel.PingInMs, QueuedMessageType.SYSTEM_MESSAGE, 10);

            PlayerInfo pInfo = Players.Find(p => p.Name.Equals(ProgramConstants.PLAYERNAME));
            if (pInfo != null)
            {
                pInfo.Ping = tunnelHandler.CurrentTunnel.PingInMs;
                UpdatePlayerPingIndicator(pInfo);
            }
        }

        private void UpdateFMVsHash()
        {
            string tdFmvsHash = GetFMVsHash(TD_FMVS_CUSTOM_COMPONENT);
            string raFmvsHash = GetFMVsHash(RA_FMVS_CUSTOM_COMPONENT);

            PlayerInfo pInfo = Players.Find(p => p.Name.Equals(ProgramConstants.PLAYERNAME));
            if (pInfo != null)
            {
                pInfo.FMVHashes[0] = tdFmvsHash;
                pInfo.FMVHashes[1] = raFmvsHash;
            }

            if (!IsHost || Players.Count > 1)
            {
                channel.SendCTCPMessage(FMVS_HASH_MESSAGE + " " + tdFmvsHash + "," + raFmvsHash, QueuedMessageType.SYSTEM_MESSAGE, 10);
            }
        }

        private void PrintTunnelServerInformation(string s)
        {
            if (tunnelHandler.CurrentTunnel == null)
            {
                AddNotice("Automatic V3 connections:");
                foreach (var player in tunnelSession.Negotiator.PlayerInfos.Where(p => p.Name != ProgramConstants.PLAYERNAME))
                    AddNotice($"{player.Name}: {player.Tunnel?.Name ?? "Not connected"}");
            }
            else
            {
                AddNotice($"Current tunnel server: {tunnelHandler.CurrentTunnel.Name} ({tunnelHandler.CurrentTunnel.Country}) " +
                    $"(Players: {tunnelHandler.CurrentTunnel.Clients}/{tunnelHandler.CurrentTunnel.MaxClients}) (Official: {tunnelHandler.CurrentTunnel.Official})");
            }
        }

        private void ShowTunnelSelectionWindow(string description)
        {
            tunnelSelectionWindow.Open(description,
                tunnelHandler.CurrentTunnel);
        }

        private void TunnelSelectionWindow_TunnelSelected(object sender, TunnelEventArgs e)
        {
            if (!IsHost)
                return;

            HandleTunnelServerChange(e.Tunnel);
            tunnelSession.BroadcastTunnel();
        }

        public void ChangeChatColor(IRCColor chatColor)
        {
            this.chatColor = chatColor;
            tbChatInput.TextColor = chatColor.XnaColor;
        }

        public override void Clear()
        {
            Channel _channel = channel;
            DetachFromChannel();

            if (_channel != null)
            {
                if (_channel.Users.Find(ProgramConstants.PLAYERNAME) != null)
                    _channel.Leave();

                connectionManager.RemoveChannel(_channel);
            }

            tunnelHandler.CurrentTunnel = null;

            GameLeft?.Invoke(this, EventArgs.Empty);
        }

        public void LeaveGameLobby()
        {
            if (IsHost)
            {
                closed = true;
                BroadcastGame();
            }

            Clear();
        }

        /// <summary>
        /// Detaches the lobby from the current IRC channel without leaving it.
        /// Used when handing off the channel to the game loading lobby.
        /// </summary>
        public void DetachFromChannel()
        {
            tunnelSelectionWindow.Disable();
            negotiationStatusPanel.Disable();
            ResetMapDownload();
            lastMapSHA1 = null;
            lastGameMode = null;
            attemptedMapUploads.Clear();
            if (channel != null)
                tunnelSession.Clear();

            base.Clear();

            if (channel != null)
            {
                channel.MessageAdded -= Channel_MessageAdded;
                channel.CTCPReceived -= Channel_CTCPReceived;
                channel.UserKicked -= Channel_UserKicked;
                channel.UserQuitIRC -= Channel_UserQuitIRC;
                channel.UserLeft -= Channel_UserLeft;
                channel.UserAdded -= Channel_UserAdded;
                channel.UserNameChanged -= Channel_UserNameChanged;
                channel.UserListReceived -= Channel_UserListReceived;

                if (!IsHost)
                {
                    channel.ChannelModesChanged -= Channel_ChannelModesChanged;
                }

                channel = null;
            }

            CustomComponentHandler.Instance.CustomComponentModified -= CustomComponentHandler_CustomComponentModified;

            Disable();
            connectionManager.ConnectionLost -= ConnectionManager_ConnectionLost;
            connectionManager.Disconnected -= ConnectionManager_Disconnected;

            gameBroadcastTimer.Enabled = false;
            closed = false;

            tbChatInput.Text = string.Empty;

            // Do not null tunnelHandler.CurrentTunnel - the loading lobby needs it
            tunnelHandler.CurrentTunnelPinged -= TunnelHandler_CurrentTunnelPinged;

            // Do not fire GameLeft - we might be switching lobbies, not leaving
            TopBar.RemovePrimarySwitchable(this);
            ResetDiscordPresence();
        }

        private void ConnectionManager_Disconnected(object sender, EventArgs e) => HandleConnectionLoss();

        private void ConnectionManager_ConnectionLost(object sender, ConnectionLostEventArgs e) => HandleConnectionLoss();

        private void HandleConnectionLoss()
        {
            Clear();
            Disable();
        }

        private void Channel_UserNameChanged(object sender, UserNameChangedEventArgs e)
        {
            Logger.Log("CnCNetGameLobby: Nickname change: " + e.OldUserName + " to " + e.User.Name);
            int index = Players.FindIndex(p => p.Name == e.OldUserName);
            if (index > -1)
            {
                PlayerInfo player = Players[index];
                player.Name = e.User.Name;
                ddPlayerNames[index].Items[0].Text = player.Name;
                AddNotice("Player " + e.OldUserName + " changed their name to " + e.User.Name);
            }
            tunnelSession.UpdatePlayers();
        }

        protected override void BtnLeaveGame_LeftClick(object sender, EventArgs e) => LeaveGameLobby();

        protected override void UpdateDiscordPresence(bool resetTimer = false)
        {
            if (discordHandler == null)
                return;

            PlayerInfo player = FindLocalPlayer();
            if (player == null || Map == null || GameMode == null)
                return;
            string side = "";
            if (ddPlayerSides.Length > Players.IndexOf(player))
                side = ddPlayerSides[Players.IndexOf(player)].SelectedItem.Text;
            string currentState = ProgramConstants.IsInGame ? "In Game" : "In Lobby";

            discordHandler.UpdatePresence(
                Map.Name, GameMode.Name, "Multiplayer",
                currentState, Players.Count, playerLimit, side,
                channel.UIName, IsHost, isCustomPassword, Locked, resetTimer);
        }

        private void Channel_UserQuitIRC(object sender, UserNameEventArgs e)
        {
            RemovePlayer(e.UserName);

            if (e.UserName == hostName)
            {
                connectionManager.MainChannel.AddMessage(new ChatMessage(
                    ERROR_MESSAGE_COLOR, "The game host abandoned the game."));
                BtnLeaveGame_LeftClick(this, EventArgs.Empty);
            }
            else
                UpdateDiscordPresence();
        }

        private void Channel_UserLeft(object sender, UserNameEventArgs e)
        {
            RemovePlayer(e.UserName);

            if (e.UserName == hostName)
            {
                connectionManager.MainChannel.AddMessage(new ChatMessage(
                    ERROR_MESSAGE_COLOR, "The game host abandoned the game."));
                BtnLeaveGame_LeftClick(this, EventArgs.Empty);
            }
            else
                UpdateDiscordPresence();
        }

        private void Channel_UserKicked(object sender, UserNameEventArgs e)
        {
            if (e.UserName == ProgramConstants.PLAYERNAME)
            {
                connectionManager.MainChannel.AddMessage(new ChatMessage(
                    ERROR_MESSAGE_COLOR, "You were kicked from the game!"));
                Clear();
                this.Visible = false;
                this.Enabled = false;
                return;
            }

            int index = Players.FindIndex(p => p.Name == e.UserName);

            if (index > -1)
            {
                tunnelSession.Negotiator.RemovePlayer(e.UserName);
                tunnelSession.InvalidateLaunch();
                Players.RemoveAt(index);
                CopyPlayerDataToUI();
                UpdateDiscordPresence();
                ClearReadyStatuses();
            }
        }

        private void Channel_UserListReceived(object sender, EventArgs e)
        {
            if (!IsHost)
            {
                if (channel.Users.Find(hostName) == null)
                {
                    connectionManager.MainChannel.AddMessage(new ChatMessage(
                        ERROR_MESSAGE_COLOR, "The game host has abandoned the game."));
                    BtnLeaveGame_LeftClick(this, EventArgs.Empty);
                }
            }
            UpdateDiscordPresence();
        }

        private void Channel_UserAdded(object sender, ChannelUserEventArgs e)
        {
            PlayerInfo pInfo = new PlayerInfo(e.User.IRCUser.Name);
            Players.Add(pInfo);
            tunnelSession.UpdatePlayers();

            if (Players.Count + AIPlayers.Count > MAX_PLAYER_COUNT && AIPlayers.Count > 0)
                AIPlayers.RemoveAt(AIPlayers.Count - 1);

            sndJoinSound.Play();

            WindowManager.FlashWindow();

            if (!IsHost)
            {
                CopyPlayerDataToUI();
                return;
            }

            if (e.User.IRCUser.Name != ProgramConstants.PLAYERNAME)
            {
                // Changing the map applies forced settings (co-op sides etc.) to the
                // new player, and it also sends an options broadcast message
                //CopyPlayerDataToUI(); This is also called by ChangeMap()
                ChangeMap(GameMode, Map);
                BroadcastPlayerOptions();
                UpdateDiscordPresence();
            }
            else
            {
                UpdateFMVsHash();
                Players[0].Ready = true;
                CopyPlayerDataToUI();
            }

            if (Players.Count >= playerLimit)
            {
                AddNotice("Player limit reached; the game room has been locked.");
                LockGame();
            }
        }

        private void RemovePlayer(string playerName)
        {
            tunnelSession.Negotiator.RemovePlayer(playerName);
            tunnelSession.InvalidateLaunch();

            PlayerInfo pInfo = Players.Find(p => p.Name == playerName);

            if (pInfo != null)
            {
                Players.Remove(pInfo);

                CopyPlayerDataToUI();

                // This might not be necessary
                if (IsHost)
                    BroadcastPlayerOptions();
            }

            sndLeaveSound.Play();

            if (IsHost && Locked && !ProgramConstants.IsInGame)
            {
                UnlockGame(true);
            }
        }

        private void Channel_ChannelModesChanged(object sender, ChannelModeEventArgs e)
        {
            if (e.ModeString == "+i")
            {
                if (Players.Count >= playerLimit)
                    AddNotice("Player limit reached; the game room has been locked.");
                else
                    AddNotice("The game host has locked the game room.");
            }
            else if (e.ModeString == "-i")
                AddNotice("The game room has been unlocked.");
        }

        private void Channel_CTCPReceived(object sender, ChannelCTCPEventArgs e)
        {
            Logger.Log("CnCNetGameLobby_CTCPReceived");

            foreach (CommandHandlerBase cmdHandler in ctcpCommandHandlers)
            {
                if (cmdHandler.Handle(e.UserName, e.Message))
                {
                    UpdateDiscordPresence();
                    return;
                }
            }

            Logger.Log("Unhandled CTCP command: " + e.Message + " from " + e.UserName);
        }

        private void Channel_MessageAdded(object sender, IRCMessageEventArgs e)
        {
            if (cncnetUserData.IsIgnored(e.Message.SenderIdent))
            {
                lbChatMessages.AddMessage(new ChatMessage(Color.Silver, "Message blocked from " + e.Message.SenderName));
            }
            else
            {
                lbChatMessages.AddMessage(e.Message);

                if (e.Message.SenderName != null)
                    sndMessageSound.Play();
            }
        }

        /// <summary>
        /// Starts the game for the game host.
        /// </summary>
        protected override void HostLaunchGame()
        {
            if (!CanLaunchWithCurrentRoster())
                return;

            if (tunnelSession.UsesV3)
            {
                HostLaunchGameV3();
                return;
            }

            if (!TryPrepareMapForLaunch(out IniFile mapIni))
                return;

            if (Players.Count > 1)
            {
                AddNotice("Contacting tunnel server...");

                List<int> playerPorts = tunnelHandler.CurrentTunnel.GetPlayerPortInfo(Players.Count);

                if (playerPorts.Count < Players.Count)
                {
                    ShowTunnelSelectionWindow("An error occured while contacting " +
                        "the CnCNet tunnel server." + Environment.NewLine + 
                        "Try picking a different tunnel server:");
                    AddNotice("An error occured while contacting the specified CnCNet " +
                        "tunnel server. Please try using a different tunnel server ", ERROR_MESSAGE_COLOR);
                    return;
                }

                StringBuilder sb = new StringBuilder("START ");
                sb.Append(UniqueGameID);
                for (int pId = 0; pId < Players.Count; pId++)
                {
                    Players[pId].Port = playerPorts[pId];
                    sb.Append(";");
                    sb.Append(Players[pId].Name);
                    sb.Append(";");
                    sb.Append("0.0.0.0:");
                    sb.Append(playerPorts[pId]);
                }
                channel.SendCTCPMessage(sb.ToString(), QueuedMessageType.SYSTEM_MESSAGE, 10);
            }
            else
            {
                Logger.Log("One player MP -- starting!");
            }

            Players.ForEach(pInfo => pInfo.IsInGame = true);

            StartGame(mapIni);
        }

        protected override void RequestPlayerOptions(int side, int color, int start, int team)
        {
            byte[] value = new byte[]
            {
                (byte)side,
                (byte)color,
                (byte)start,
                (byte)team
            };

            int intValue = BitConverter.ToInt32(value, 0);

            channel.SendCTCPMessage(
                string.Format("OR {0}", intValue),
                QueuedMessageType.GAME_SETTINGS_MESSAGE, 6);
        }

        protected override void RequestReadyStatus()
        {
            if (Map == null || GameMode == null)
            {
                AddNotice("The game host needs to select a different map or " + 
                    "you will be unable to participate in the match.");
                return;
            }

            if (chkAutoReady.Checked)
                channel.SendCTCPMessage("R 2", QueuedMessageType.GAME_PLAYERS_READY_STATUS_MESSAGE, 5);
            else
                channel.SendCTCPMessage("R 1", QueuedMessageType.GAME_PLAYERS_READY_STATUS_MESSAGE, 5);
        }

        protected override void AddNotice(string message, Color color) => channel.AddMessage(new ChatMessage(color, message));

        /// <summary>
        /// Handles player option requests received from non-host players.
        /// </summary>
        private void HandleOptionsRequest(string playerName, int options)
        {
            if (!IsHost)
                return;

            if (ProgramConstants.IsInGame)
                return;

            PlayerInfo pInfo = Players.Find(p => p.Name == playerName);

            if (pInfo == null)
                return;

            byte[] bytes = BitConverter.GetBytes(options);

            int side = bytes[0];
            int color = bytes[1];
            int start = bytes[2];
            int team = bytes[3];

            if (side < 0 || side > SideCount + RandomSelectorCount)
                return;

            if (color < 0 || color > MPColors.Count)
                return;

            var disallowedSides = GetDisallowedSides();

            if (side > 0 && side <= SideCount && disallowedSides[side - 1])
                return;

            if (Map.CoopInfo != null)
            {
                if (Map.CoopInfo.DisallowedPlayerSides.Contains(side - 1) || side == SideCount + RandomSelectorCount)
                    return;

                if (Map.CoopInfo.DisallowedPlayerColors.Contains(color - 1))
                    return;
            }

            if (start < 0 || start > Map.StartingLocationCount)
                return;

            if (team < 0 || team > 4)
                return;

            if (side != pInfo.SideId 
                || start != pInfo.StartingLocation 
                || team != pInfo.TeamId)
            {
                ClearReadyStatuses();
            }

            pInfo.SideId = side;
            pInfo.ColorId = color;
            pInfo.StartingLocation = start;
            pInfo.TeamId = team;

            CopyPlayerDataToUI();
            BroadcastPlayerOptions();
        }

        /// <summary>
        /// Handles "I'm ready" messages received from non-host players.
        /// </summary>
        private void HandleReadyRequest(string playerName, int readyStatus)
        {
            if (!IsHost)
                return;

            PlayerInfo pInfo = Players.Find(p => p.Name == playerName);

            if (pInfo == null)
                return;

            pInfo.Ready = readyStatus > 0;
            pInfo.AutoReady = readyStatus > 1;

            CopyPlayerDataToUI();
            BroadcastPlayerOptions();
        }

        /// <summary>
        /// Broadcasts player options to non-host players.
        /// </summary>
        protected override void BroadcastPlayerOptions()
        {
            tunnelSession.InvalidateLaunch();
            // Broadcast player options
            StringBuilder sb = new StringBuilder("PO ");
            foreach (PlayerInfo pInfo in Players.Concat(AIPlayers))
            {
                if (pInfo.IsAI)
                    sb.Append(pInfo.AILevel);
                else
                    sb.Append(pInfo.Name);
                sb.Append(";");

                // Combine the options into one integer to save bandwidth in
                // cases where the player uses default options (this is common for AI players)
                // Will hopefully make GameSurge kicking people a bit less common
                byte[] byteArray = new byte[]
                {
                    (byte)pInfo.TeamId,
                    (byte)pInfo.StartingLocation,
                    (byte)pInfo.ColorId,
                    (byte)pInfo.SideId,
                };

                int value = BitConverter.ToInt32(byteArray, 0);
                sb.Append(value);
                sb.Append(";");
                if (!pInfo.IsAI)
                {
                    if (pInfo.AutoReady)
                        sb.Append(2);
                    else
                        sb.Append(Convert.ToInt32(pInfo.Ready));
                    sb.Append(';');
                }
            }

            channel.SendCTCPMessage(sb.ToString(), QueuedMessageType.GAME_PLAYERS_MESSAGE, 11);
        }

        /// <summary>
        /// Handles player option messages received from the game host.
        /// </summary>
        private void ApplyPlayerOptions(string sender, string message)
        {
            if (IsHost || channel == null || sender != hostName ||
                !TryParsePlayerOptions(message, out var players, out var aiPlayers))
            {
                return;
            }

            Players.Clear();
            Players.AddRange(players);
            AIPlayers.Clear();
            AIPlayers.AddRange(aiPlayers);

            tunnelSession.UpdatePlayers();
            CopyPlayerDataToUI();
        }

        private bool TryParsePlayerOptions(string message, out List<PlayerInfo> players, out List<PlayerInfo> aiPlayers)
        {
            players = new List<PlayerInfo>();
            aiPlayers = new List<PlayerInfo>();
            if (string.IsNullOrEmpty(message))
                return false;

            string[] parts = message.Split(';');
            int partCount = parts.Length;
            // The sender writes a separator after the last record.
            if (parts[partCount - 1].Length == 0)
                partCount--;

            var playerNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0, recordCount = 0; i < partCount; recordCount++)
            {
                string name = parts[i];
                if (recordCount >= MAX_PLAYER_COUNT || name.Length == 0)
                    return false;

                bool isAI = int.TryParse(name, out int aiLevel);
                if (isAI)
                {
                    if (aiLevel < 0 || aiLevel >= ProgramConstants.AI_LEVEL_COUNT)
                        return false;
                }
                else if (char.IsDigit(name[0]) || name[0] == '-' || name[0] == '+')
                {
                    // A numeric record that failed integer parsing cannot be a nickname.
                    return false;
                }

                int recordLength = isAI ? AI_PLAYER_OPTIONS_LENGTH : HUMAN_PLAYER_OPTIONS_LENGTH;
                if (partCount - i < recordLength || !int.TryParse(parts[i + 1], out int options))
                    return false;

                int readyStatus = 1;
                if (!isAI && (!int.TryParse(parts[i + 2], out readyStatus) || readyStatus < 0 || readyStatus > 2))
                    return false;

                const int maxTeams = 4;
                byte[] fields = BitConverter.GetBytes(options);
                if (fields[0] > maxTeams || fields[1] > MAX_PLAYER_COUNT || fields[2] > MPColors.Count ||
                    fields[3] > SideCount + RandomSelectorCount)
                {
                    return false;
                }

                i += recordLength;

                var player = new PlayerInfo
                {
                    TeamId = fields[0],
                    StartingLocation = fields[1],
                    ColorId = fields[2],
                    SideId = fields[3],
                    IsAI = isAI,
                    Ready = readyStatus > 0,
                    AutoReady = readyStatus == 2
                };

                if (isAI)
                {
                    player.AILevel = aiLevel;
                    player.Name = AILevelToName(aiLevel);
                    aiPlayers.Add(player);
                }
                else
                {
                    // The client may have received a PART or KICK before this roster arrived.
                    ChannelUser channelUser = channel.Users.Find(name);
                    if (channelUser == null)
                        continue;

                    player.Name = channelUser.IRCUser.Name;
                    if (!playerNames.Add(player.Name))
                        return false;

                    players.Add(player);
                }
            }

            return playerNames.Contains(ProgramConstants.PLAYERNAME);
        }

        /// <summary>
        /// Broadcasts game options to non-host players
        /// when the host has changed an option.
        /// </summary>
        protected override void OnGameOptionChanged()
        {
            tunnelSession.InvalidateLaunch();

            base.OnGameOptionChanged();

            if (!IsHost)
                return;

            tunnelSession.BroadcastTunnel();

            bool[] optionValues = new bool[CheckBoxes.Count];
            for (int i = 0; i < CheckBoxes.Count; i++)
                optionValues[i] = CheckBoxes[i].Checked;

            // Let's pack the booleans into bytes
            List<byte> byteList = Conversions.BoolArrayIntoBytes(optionValues).ToList();
            
            while (byteList.Count % 4 != 0)
                byteList.Add(0);

            int integerCount = byteList.Count / 4;
            byte[] byteArray = byteList.ToArray();

            ExtendedStringBuilder sb = new ExtendedStringBuilder("GO ", true, ';');

            for (int i = 0; i < integerCount; i++)
                sb.Append(BitConverter.ToInt32(byteArray, i * 4));

            // We don't gain much in most cases by packing the drop-down values
            // (because they're bytes to begin with, and usually non-zero),
            // so let's just transfer them as usual

            foreach (GameLobbyDropDown dd in DropDowns)
                sb.Append(dd.SelectedIndex);

            sb.Append(Convert.ToInt32(Map.Official));
            sb.Append(Map.SHA1);
            sb.Append(GameMode.Name);
            sb.Append(FrameSendRate);
            sb.Append(MaxAhead);
            sb.Append(ProtocolVersion);
            sb.Append(RandomSeed);
            sb.Append((int)GameOptionFlags);

            channel.SendCTCPMessage(sb.ToString(), QueuedMessageType.GAME_SETTINGS_MESSAGE, 11);
        }

        /// <summary>
        /// Handles game option messages received from the game host.
        /// </summary>
        private void ApplyGameOptions(string sender, string message)
        {
            if (sender != hostName)
                return;

            string[] parts = message.Split(';');

            int checkBoxIntegerCount = (CheckBoxes.Count / 32) + 1;

            int partIndex = checkBoxIntegerCount + DropDowns.Count;

            if (parts.Length < partIndex + 7)
            {
                AddNotice("The game host has sent an invalid game options message! " +
                    "The game host's game version might be different from yours.", Color.Red);
                return;
            }

            string mapOfficial = parts[partIndex];
            bool isMapOfficial = Conversions.BooleanFromString(mapOfficial, true);

            string mapSHA1 = parts[partIndex + 1];
            if (!MapSharer.IsValidMapSHA1(mapSHA1))
            {
                AddNotice("The game host has sent an invalid map hash.", Color.Red);
                return;
            }

            string gameMode = parts[partIndex + 2];

            int frameSendRate = Conversions.IntFromString(parts[partIndex + 3], FrameSendRate);
            if (frameSendRate != FrameSendRate)
            {
                FrameSendRate = frameSendRate;
                AddNotice("The game host has changed FrameSendRate (order lag) to " + frameSendRate);
            }

            int maxAhead = Conversions.IntFromString(parts[partIndex + 4], MaxAhead);
            if (maxAhead != MaxAhead)
            {
                MaxAhead = maxAhead;
                AddNotice("The game host has changed MaxAhead to " + maxAhead);
            }

            int protocolVersion = Conversions.IntFromString(parts[partIndex + 5], ProtocolVersion);
            if (protocolVersion != ProtocolVersion)
            {
                ProtocolVersion = protocolVersion;
                AddNotice("The game host has changed ProtocolVersion to " + protocolVersion);
            }

            GameMode currentGameMode = GameMode;
            Map currentMap = Map;

            if (lastMapSHA1 != mapSHA1 || isMapOfficial)
                ResetMapDownload();

            lastGameMode = gameMode;
            lastMapSHA1 = mapSHA1;

            GameMode = GameModes.Find(gm => gm.Name == gameMode);
            if (GameMode == null)
            {
                ChangeMap(null, null);

                if (!isMapOfficial)
                    RequestMap();
                else
                    ShowOfficialMapMissingMessage(mapSHA1);
            }
            else
            {
                Map = GameMode.Maps.Find(map => map.SHA1 == mapSHA1);

                if (Map == null)
                {
                    ChangeMap(null, null);

                    if (!isMapOfficial)
                        RequestMap();
                    else
                        ShowOfficialMapMissingMessage(mapSHA1);
                }
                else if (GameMode != currentGameMode || Map != currentMap)
                    ChangeMap(GameMode, Map);
            }

            // By changing the game options after changing the map, we know which
            // game options were changed by the map and which were changed by the game host

            // If the map doesn't exist on the local installation, it's impossible
            // to know which options were set by the host and which were set by the
            // map, so we'll just assume that the host has set all the options.
            // Very few (if any) custom maps force options, so it'll be correct nearly always

            for (int i = 0; i < checkBoxIntegerCount; i++)
            {
                if (parts.Length <= i)
                    return;

                int checkBoxStatusInt;
                bool success = int.TryParse(parts[i], out checkBoxStatusInt);

                if (!success)
                {
                    AddNotice("Failed to parse check box options sent by game host!" +
                        "The game host's game version might be different from yours.", Color.Red);
                    return;
                }

                byte[] byteArray = BitConverter.GetBytes(checkBoxStatusInt);
                bool[] boolArray = Conversions.BytesIntoBoolArray(byteArray);

                for (int optionIndex = 0; optionIndex < boolArray.Length; optionIndex++)
                {
                    int gameOptionIndex = i * 32 + optionIndex;

                    if (gameOptionIndex >= CheckBoxes.Count)
                        break;

                    GameLobbyCheckBox checkBox = CheckBoxes[gameOptionIndex];

                    if (checkBox.Checked != boolArray[optionIndex])
                    {
                        if (boolArray[optionIndex])
                            AddNotice("The game host has enabled " + checkBox.Text);
                        else
                            AddNotice("The game host has disabled " + checkBox.Text);
                    }

                    CheckBoxes[gameOptionIndex].Checked = boolArray[optionIndex];
                }
            }

            for (int i = checkBoxIntegerCount; i < DropDowns.Count + checkBoxIntegerCount; i++)
            {
                if (parts.Length <= i)
                {
                    AddNotice("The game host has sent an invalid game options message! " +
                        "The game host's game version might be different from yours.", Color.Red);
                    return;
                }

                int ddSelectedIndex;
                bool success = int.TryParse(parts[i], out ddSelectedIndex);

                if (!success)
                {
                    AddNotice("Failed to parse drop down options sent by game host (2)! " +
                        "The game host's game version might be different from yours.", Color.Red);
                    return;
                }

                if (i - checkBoxIntegerCount >= DropDowns.Count)
                {
                    AddNotice("The game host has sent an invalid game options message! " +
                        "The game host's game version might be different from yours.", Color.Red);
                    return;
                }

                GameLobbyDropDown dropDown = DropDowns[i - checkBoxIntegerCount];

                if (ddSelectedIndex < -1 || ddSelectedIndex >= dropDown.Items.Count)
                    continue;

                if (dropDown.SelectedIndex != ddSelectedIndex)
                {
                    string ddName = dropDown.OptionName;
                    if (dropDown.OptionName == null)
                        ddName = dropDown.Name;

                    if (ddSelectedIndex > -1)
                        AddNotice("The game host has set " + ddName + " to " + dropDown.Items[ddSelectedIndex].Text);
                    else
                        AddNotice("The game host has cleared " + ddName);
                }

                dropDown.SelectedIndex = ddSelectedIndex;
            }

            int randomSeed;
            bool parseSuccess = int.TryParse(parts[partIndex + 6], out randomSeed);

            if (!parseSuccess)
            {
                AddNotice("Failed to parse random seed from game options message! " +
                    "The game host's game version might be different from yours.", Color.Red);
            }

            GameOptionFlags gameOptionFlags = (GameOptionFlags)Conversions.IntFromString(parts[partIndex + 7],
                (int)GameOptionFlags);

            SetRandomStartingLocations(IsGameOptionFlagEnabled(GameOptionFlags.RandomizeStartingLocations, gameOptionFlags));
            SetNoRNG(IsGameOptionFlagEnabled(GameOptionFlags.NoRNG, gameOptionFlags));

            RandomSeed = randomSeed;
        }

        private void RequestMap()
        {
            if (UserINISettings.Instance.EnableMapSharing)
            {
                if (mapDownloadState != MapDownloadState.None)
                    return;

                mapDownloadState = MapDownloadState.AwaitingConfirmation;
                AddNotice("The game host has selected a map that doesn't exist on your installation.");
                mapSharingConfirmationPanel.ShowForMapDownload();
            }
            else
            {
                ResetMapDownload();
                AddNotice("The game host has selected a map that doesn't exist on your installation. " +
                    "Because you've disabled map sharing, it cannot be transferred. The game host needs " +
                    "to change the map or you will be unable to participate in the match.");
                channel.SendCTCPMessage(MAP_SHARING_DISABLED_MESSAGE, QueuedMessageType.SYSTEM_MESSAGE, 9);
            }
        }

        private void ShowOfficialMapMissingMessage(string sha1)
        {
            AddNotice("The game host has selected an official map that doesn't exist on your installation. " +
                "This could mean that the game host has modified game files, or is running a different game version. " +
                "They need to change the map or you will be unable to participate in the match.");
            channel.SendCTCPMessage(MAP_SHARING_FAIL_MESSAGE + " " + sha1, QueuedMessageType.SYSTEM_MESSAGE, 9);
        }

        private void MapSharingConfirmationPanel_MapDownloadConfirmed(object sender, EventArgs e)
        {
            if (mapDownloadState != MapDownloadState.AwaitingConfirmation)
                return;

            if (!CanDownloadSelectedMap(lastMapSHA1))
            {
                ResetMapDownload();
                return;
            }

            AddNotice("Attempting to download map.");
            StartMapDownload(retry: false);
        }

        private bool CanDownloadSelectedMap(string sha1) =>
            channel != null && !IsHost && Map == null && lastMapSHA1 == sha1 &&
            UserINISettings.Instance.EnableMapSharing;

        private bool IsDownloadingSelectedMap(string sha1) =>
            (mapDownloadState == MapDownloadState.Downloading || mapDownloadState == MapDownloadState.Retrying) &&
            CanDownloadSelectedMap(sha1);

        private void StartMapDownload(bool retry)
        {
            mapDownloadState = retry ? MapDownloadState.Retrying : MapDownloadState.Downloading;
            mapSharingConfirmationPanel.SetDownloadingStatus();
            MapSharer.DownloadMap(lastMapSHA1, localGame);
        }

        private void ResetMapDownload()
        {
            mapDownloadState = MapDownloadState.None;
            hostMapUploadState = HostMapUploadState.Unknown;
            mapSharingConfirmationPanel.Disable();
        }

        protected override void ChangeMap(GameMode gameMode, Map map)
        {
            if (map != null)
                ResetMapDownload();

            base.ChangeMap(gameMode, map);
        }

        /// <summary>
        /// Signals other players that the local player has returned from the game,
        /// and unlocks the game as well as generates a new random seed as the game host.
        /// </summary>
        protected override void GameProcessExited()
        {
            tunnelHandler.StopGameBridge();
            base.GameProcessExited();
            if (channel == null)
            {
                tunnelHandler.ReleaseLocalGamePort();
                return;
            }

            channel.SendCTCPMessage("RETURN", QueuedMessageType.SYSTEM_MESSAGE, 20);
            ReturnNotification(ProgramConstants.PLAYERNAME);

            if (IsHost)
            {
                RandomSeed = new Random().Next();
                OnGameOptionChanged();
                ClearReadyStatuses();
                CopyPlayerDataToUI();
                BroadcastPlayerOptions();

                if (Players.Count < playerLimit)
                    UnlockGame(true);
            }
        }

        /// <summary>
        /// Handles the "START" (game start) command sent by the game host.  
        /// </summary>
        private void NonHostLaunchGame(string sender, string message)
        {
            if (sender != hostName || IsHost || ProgramConstants.IsInGame ||
                tunnelSession.UsesV3 || !tunnelSession.CanAcceptStart || !CanLaunchWithCurrentRoster())
            {
                return;
            }

            string[] parts = message.Split(';');

            if (parts.Length < 1)
                return;

            int gameId = Conversions.IntFromString(parts[0], -1);
            if (gameId < 0 || !TryPrepareMapForLaunch(out IniFile mapIni))
                return;

            UniqueGameID = gameId;
            for (int i = 1; i < parts.Length; i += 2)
            {
                if (parts.Length <= i + 1)
                    return;

                string pName = parts[i];
                string[] ipAndPort = parts[i + 1].Split(':');

                if (ipAndPort.Length < 2)
                    return;

                int port;
                bool success = int.TryParse(ipAndPort[1], out port);

                if (!success)
                    return;

                PlayerInfo pInfo = Players.Find(p => p.Name == pName);

                if (pInfo == null)
                    return;

                pInfo.Port = port;
            }

            StartGame(mapIni);
        }

        private bool CanLaunchWithCurrentRoster()
        {
            if (FindLocalPlayer() == null)
            {
                AddNotice("Unable to start the game because your player is missing from the lobby roster.", Color.Red);
                return false;
            }

            if (Players.Count + AIPlayers.Count > MAX_PLAYER_COUNT)
            {
                AddNotice("Unable to start the game because the lobby has too many players.", Color.Red);
                return false;
            }

            if (Map == null || GameMode == null)
            {
                AddNotice("Unable to start the game because the selected map is unavailable.", Color.Red);
                return false;
            }

            int randomColorCount = Players.Concat(AIPlayers).Count(player => player.ColorId == 0);
            if (GetFreePlayerColors().Count < randomColorCount)
            {
                AddNotice("Unable to start the game because there are not enough available player colors.", Color.Red);
                return false;
            }

            return true;
        }

        protected override void StartGame(IniFile mapIni)
        {
            AddNotice("Starting game..");

            FileHashCalculator fhc = new FileHashCalculator();
            fhc.CalculateHashes(GameModes);

            if (gameFilesHash != fhc.GetCompleteHash())
            {
                Logger.Log("Game files modified during client session!");
                channel.SendCTCPMessage(CHEAT_DETECTED_MESSAGE, QueuedMessageType.INSTANT_MESSAGE, 0);
                HandleCheatDetectedMessage(ProgramConstants.PLAYERNAME);
            }

            try
            {
                base.StartGame(mapIni);
            }
            catch
            {
                tunnelHandler.StopGameBridge();
                Players.ForEach(p => p.IsInGame = false);
                throw;
            }
        }

        protected override void WriteSpawnIniAdditions(IniFile iniFile)
        {
            base.WriteSpawnIniAdditions(iniFile);

            iniFile.SetStringValue("Tunnel", "Ip", tunnelSession.UsesV3 ? "127.0.0.1" : tunnelHandler.CurrentTunnel.Address);
            iniFile.SetIntValue("Tunnel", "Port", tunnelSession.UsesV3 ? tunnelHandler.ReservedGamePort.Value : tunnelHandler.CurrentTunnel.Port);

            iniFile.SetIntValue("Settings", "GameID", UniqueGameID);
            iniFile.SetBooleanValue("Settings", "Host", IsHost);

            PlayerInfo localPlayer = FindLocalPlayer();

            if (localPlayer == null)
                return;

            iniFile.SetIntValue("Settings", "Port", localPlayer.Port);
        }

        protected override void SendChatMessage(string message) => channel.SendChatMessage(message, chatColor);

        #region Notifications

        private void HandleNotification(string sender, Action handler)
        {
            if (sender != hostName)
                return;

            handler();
        }

        private void HandleIntNotification(string sender, int parameter, Action<int> handler)
        {
            if (sender != hostName)
                return;

            handler(parameter);
        }

        protected override void GetReadyNotification()
        {
            base.GetReadyNotification();

            WindowManager.FlashWindow();
            TopBar.SwitchToPrimary();

            if (IsHost)
                channel.SendCTCPMessage("GETREADY", QueuedMessageType.GAME_GET_READY_MESSAGE, 0);
        }

        protected override void AISpectatorsNotification()
        {
            base.AISpectatorsNotification();

            if (IsHost)
                channel.SendCTCPMessage("AISPECS", QueuedMessageType.GAME_NOTIFICATION_MESSAGE, 0);
        }

        protected override void InsufficientPlayersNotification()
        {
            base.InsufficientPlayersNotification();

            if (IsHost)
                channel.SendCTCPMessage("INSFSPLRS", QueuedMessageType.GAME_NOTIFICATION_MESSAGE, 0);
        }

        protected override void TooManyPlayersNotification()
        {
            base.TooManyPlayersNotification();

            if (IsHost)
                channel.SendCTCPMessage("TMPLRS", QueuedMessageType.GAME_NOTIFICATION_MESSAGE, 0);
        }

        protected override void FMVHashMismatchNotification()
        {
            base.FMVHashMismatchNotification();

            if (IsHost)
                channel.SendCTCPMessage(FMV_HASH_MISMATCH_NOTIFICATION, QueuedMessageType.GAME_NOTIFICATION_MESSAGE, 0);
        }

        protected override void FMVNotInstalledNotification()
        {
            base.FMVNotInstalledNotification();

            if (IsHost)
                channel.SendCTCPMessage(FMVS_NOT_INSTALLED_NOTIFICATION, QueuedMessageType.GAME_NOTIFICATION_MESSAGE, 0);
        }

        protected override void SharedColorsNotification()
        {
            base.SharedColorsNotification();

            if (IsHost)
                channel.SendCTCPMessage("CLRS", QueuedMessageType.GAME_NOTIFICATION_MESSAGE, 0);
        }

        protected override void SharedStartingLocationNotification()
        {
            base.SharedStartingLocationNotification();

            if (IsHost)
                channel.SendCTCPMessage("SLOC", QueuedMessageType.GAME_NOTIFICATION_MESSAGE, 0);
        }

        protected override void LockGameNotification()
        {
            base.LockGameNotification();

            if (IsHost)
                channel.SendCTCPMessage("LCKGME", QueuedMessageType.GAME_NOTIFICATION_MESSAGE, 0);
        }

        protected override void NotVerifiedNotification(int playerIndex)
        {
            base.NotVerifiedNotification(playerIndex);

            if (IsHost)
                channel.SendCTCPMessage("NVRFY " + playerIndex, QueuedMessageType.GAME_NOTIFICATION_MESSAGE, 0);
        }

        protected override void StillInGameNotification(int playerIndex)
        {
            base.StillInGameNotification(playerIndex);

            if (IsHost)
                channel.SendCTCPMessage("INGM " + playerIndex, QueuedMessageType.GAME_NOTIFICATION_MESSAGE, 0);
        }

        private void ReturnNotification(string sender)
        {
            AddNotice(sender + " has returned from the game.");

            PlayerInfo pInfo = Players.Find(p => p.Name == sender);

            if (pInfo != null)
                pInfo.IsInGame = false;

            sndReturnSound.Play();
        }

        private void HandleTunnelPing(string sender, int ping)
        {
            PlayerInfo pInfo = Players.Find(p => p.Name.Equals(sender));
            if (pInfo != null)
            {
                pInfo.Ping = ping;
                UpdatePlayerPingIndicator(pInfo);
            }
        }

        private void HandleFMVHashMessage(string sender, string hashString)
        {
            string[] parts = hashString.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length != 2)
            {
                Logger.Log("Invalid FMV state message received from " + sender + ": " + hashString);
                AddNotice("Invalid FMV state message received from " + sender, Color.Yellow);
                return;
            }

            PlayerInfo pInfo = Players.Find(p => p.Name.Equals(sender));
            if (pInfo != null)
            {
                pInfo.FMVHashes[0] = parts[0];
                pInfo.FMVHashes[1] = parts[1];
            }
        }

        private void FileHashNotification(string sender, string filesHash)
        {
            if (!IsHost)
                return;

            PlayerInfo pInfo = Players.Find(p => p.Name == sender);

            if (pInfo != null)
                pInfo.Verified = true;

            if (filesHash != gameFilesHash)
            {
                channel.SendCTCPMessage("MM " + sender, QueuedMessageType.GAME_CHEATER_MESSAGE, 10);
                CheaterNotification(ProgramConstants.PLAYERNAME, sender);
            }
        }

        private void CheaterNotification(string sender, string cheaterName)
        {
            if (sender != hostName)
                return;

            AddNotice("Player " + cheaterName + " has different files compared to the game host. Either " + 
                cheaterName + " or the game host could be cheating.", Color.Red);
        }

        protected override void BroadcastDiceRoll(int dieSides, int[] results)
        {
            string resultString = string.Join(",", results);
            channel.SendCTCPMessage($"{DICE_ROLL_MESSAGE} {dieSides},{resultString}", QueuedMessageType.CHAT_MESSAGE, 0);
            PrintDiceRollResult(ProgramConstants.PLAYERNAME, dieSides, results);
        }

        #endregion

        protected override void HandleLockGameButtonClick()
        {
            if (!Locked)
            {
                AddNotice("You've locked the game room.");
                LockGame();
            }
            else
            {
                if (Players.Count < playerLimit)
                {
                    AddNotice("You've unlocked the game room.");
                    UnlockGame(false);
                }
                else
                    AddNotice(string.Format(
                        "Cannot unlock game; the player limit ({0}) has been reached.", playerLimit));
            }
        }

        protected override void LockGame()
        {
            connectionManager.SendCustomMessage(new QueuedMessage(
                string.Format("MODE {0} +i", channel.ChannelName), QueuedMessageType.INSTANT_MESSAGE, -1));

            Locked = true;
            btnLockGame.Text = "Unlock Game";
            AccelerateGameBroadcasting();
        }

        protected override void UnlockGame(bool announce)
        {
            connectionManager.SendCustomMessage(new QueuedMessage(
                string.Format("MODE {0} -i", channel.ChannelName), QueuedMessageType.INSTANT_MESSAGE, -1));

            Locked = false;
            if (announce)
                AddNotice("The game room has been unlocked.");
            btnLockGame.Text = "Lock Game";
            AccelerateGameBroadcasting();
        }

        protected override void KickPlayer(int playerIndex)
        {
            if (playerIndex >= Players.Count)
                return;

            var pInfo = Players[playerIndex];

            AddNotice("Kicking " + pInfo.Name + " from the game...");
            channel.SendKickMessage(pInfo.Name, 8);
        }

        protected override void BanPlayer(int playerIndex)
        {
            if (playerIndex >= Players.Count)
                return;

            var pInfo = Players[playerIndex];

            var user = connectionManager.UserList.Find(u => u.Name == pInfo.Name);

            if (user != null)
            {
                AddNotice("Banning and kicking " + pInfo.Name + " from the game...");
                channel.SendBanMessage(user.Hostname, 8);
                channel.SendKickMessage(user.Name, 8);
            }
        }

        private void HandleCheatDetectedMessage(string sender) => 
            AddNotice(sender + " has modified game files during the client session. They are likely attempting to cheat!", Color.Red);

        private void HandleTunnelServerChangeMessage(string sender, string tunnelAddressAndPort)
        {
            if (sender != hostName || IsHost)
                return;

            if (!tunnelHandler.TryGetGameTunnel(tunnelAddressAndPort, out var tunnel))
            {
                tunnelSession.MarkTunnelUnavailable();
                AddNotice("The game host selected an unavailable tunnel server.", Color.Yellow);
                return;
            }

            tunnelSession.ConfirmTunnel();
            if (tunnel != tunnelHandler.CurrentTunnel)
                HandleTunnelServerChange(tunnel);
        }

        /// <summary>
        /// Changes the tunnel server used for the game.
        /// </summary>
        /// <param name="tunnel">The new tunnel server to use.</param>
        private void HandleTunnelServerChange(CnCNetTunnel tunnel)
        {
            if (!tunnelSession.ChangeTunnel(tunnel))
                return;
            AddNotice($"The game host has changed the tunnel server to: {(tunnel == null ? "Automatic (V3 per-player)" : tunnel.Name)}");
            UpdatePing();
        }

        #region Saved game loading lobby switch

        private string CheckErrorForSwitchingToGameLoadingLobby(out IniFile spawnSGIni)
        {
            spawnSGIni = null;
            string spawnSGPath = ProgramConstants.GamePath + MultiplayerSaveGameManager.SAVED_GAME_SPAWN_INI;

            if (!File.Exists(spawnSGPath))
            {
                return "No saved multiplayer game data found!";
            }

            if (MultiplayerSaveGameManager.GetSaveGameCount() == 0)
            {
                return "No multiplayer saved games available.";
            }

            spawnSGIni = new IniFile(spawnSGPath);

            if (IsHost && !spawnSGIni.GetBooleanValue("Settings", "Host", false))
            {
                return "You were not the host of the saved multiplayer game.";
            }

            string localPlayerName = spawnSGIni.GetStringValue("Settings", "Name", string.Empty);
            if (localPlayerName != ProgramConstants.PLAYERNAME)
            {
                return "The saved multiplayer game was created with a different host name: " + localPlayerName;
            }

            List<string> savedGamePlayerNames = GetSavedGamePlayerNames(spawnSGIni);

            foreach (PlayerInfo player in Players)
            {
                if (!savedGamePlayerNames.Contains(player.Name))
                {
                    return "Cannot switch to saved game loading: player " + player.Name + " is not in the saved game.";
                }
            }

            return null;
        }

        /// <summary>
        /// Initiates switching from the game lobby to the game loading lobby.
        /// Only the game host can perform this action.
        /// </summary>
        private void InitiateSwitchToLoadingLobby()
        {
            if (!IsHost)
                return;

            string error = CheckErrorForSwitchingToGameLoadingLobby(out IniFile spawnSGIni);
            if (error != null)
            {
                AddNotice(error);
                return;
            }

            string newPassword = Utilities.CalculateSHA1ForString(
                spawnSGIni.GetStringValue("Settings", "GameID", string.Empty)).Substring(0, 10);

            AddNotice("Switching to saved game loading lobby...");
            LockGame();

            channel.SendCTCPMessage(SWITCH_TO_LOAD_GAME_MESSAGE, QueuedMessageType.SYSTEM_MESSAGE, 10);

            string oldPassword = channel.Password;

            SwitchToGameLoadingLobby?.Invoke(this, new SwitchLobbyEventArgs(
                channel, hostName, tunnelHandler.CurrentTunnel, true,
                playerLimit, oldPassword, newPassword, isCustomPassword));
        }

        /// <summary>
        /// Returns a list of player names present in the saved game's spawnSG.ini.
        /// </summary>
        private List<string> GetSavedGamePlayerNames(IniFile spawnSGIni)
        {
            List<string> names = new List<string>();
            names.Add(ProgramConstants.PLAYERNAME);

            int playerCount = spawnSGIni.GetIntValue("Settings", "PlayerCount", 0);
            for (int i = 1; i < playerCount; i++)
            {
                string name = spawnSGIni.GetStringValue("Other" + i, "Name", string.Empty);
                if (!string.IsNullOrEmpty(name))
                    names.Add(name);
            }

            return names;
        }

        /// <summary>
        /// Handles the LOADGAME CTCP command sent by the game host.
        /// Non-host players switch to the game loading lobby upon receiving this.
        /// </summary>
        private void HandleSwitchToLoadGameMessage(string sender)
        {
            if (sender != hostName)
                return;

            if (IsHost)
                return;

            string error = CheckErrorForSwitchingToGameLoadingLobby(out IniFile spawnSGIni);
            if (error != null)
            {
                connectionManager.MainChannel.AddMessage(new ChatMessage(Color.Yellow, "The game host switched to the game loading lobby, but an error was encountered: " + error));
                LeaveGameLobby();
                return;
            }

            AddNotice("The game host is switching to saved game loading lobby...");

            string newPassword = Utilities.CalculateSHA1ForString(
                spawnSGIni.GetStringValue("Settings", "GameID", string.Empty)).Substring(0, 10);
            string oldPassword = channel.Password;

            SwitchToGameLoadingLobby?.Invoke(this, new SwitchLobbyEventArgs(
                channel, hostName, tunnelHandler.CurrentTunnel, false,
                playerLimit, oldPassword, newPassword, isCustomPassword));
        }

        #endregion

        #region CnCNet map sharing

        private void MapSharer_MapDownloadFailed(object sender, MapSharingHashEventArgs e) 
            => WindowManager.AddCallback(new Action<MapSharingHashEventArgs>(MapSharer_HandleMapDownloadFailed), e);

        private void MapSharer_HandleMapDownloadFailed(MapSharingHashEventArgs e)
        {
            if (!IsDownloadingSelectedMap(e.SHA1))
                return;

            if (mapDownloadState == MapDownloadState.Downloading && e.MapNotFound)
            {
                if (hostMapUploadState == HostMapUploadState.Available)
                {
                    StartMapDownload(retry: true);
                    return;
                }

                if (hostMapUploadState == HostMapUploadState.Unknown)
                {
                    mapDownloadState = MapDownloadState.WaitingForUpload;
                    AddNotice("Requesting the game host to upload the map to the CnCNet map database.");
                    channel.SendCTCPMessage(MAP_SHARING_UPLOAD_REQUEST + " " + e.SHA1, QueuedMessageType.SYSTEM_MESSAGE, 9);
                    return;
                }
            }

            FailMapDownload(e.SHA1);
        }

        private void MapSharer_MapDownloadComplete(object sender, MapSharingHashEventArgs e) =>
            WindowManager.AddCallback(new Action<MapSharingHashEventArgs>(MapSharer_HandleMapDownloadComplete), e);

        private void MapSharer_HandleMapDownloadComplete(MapSharingHashEventArgs e)
        {
            Logger.Log("Map " + e.SHA1 + " downloaded, parsing.");
            string mapPath = "Maps/Custom/" + e.SHA1;
            Map map = MapLoader.LoadCustomMap(mapPath, out string returnMessage);
            if (!IsDownloadingSelectedMap(e.SHA1))
                return;

            if (map == null)
            {
                AddNotice(returnMessage, Color.Red);
                FailMapDownload(e.SHA1);
                return;
            }

            AddNotice(returnMessage);
            ChangeMap(GameModes.Find(gm => gm.Name == lastGameMode), map);
        }

        private void FailMapDownload(string sha1)
        {
            mapDownloadState = MapDownloadState.Failed;
            AddNotice("Download of the custom map failed. The host needs to change the map or you will be unable to participate in this match.");
            mapSharingConfirmationPanel.SetFailedStatus();
            channel.SendCTCPMessage(MAP_SHARING_FAIL_MESSAGE + " " + sha1, QueuedMessageType.SYSTEM_MESSAGE, 9);
        }

        private void MapSharer_MapUploadFailed(object sender, MapEventArgs e) =>
            WindowManager.AddCallback(new Action<MapEventArgs>(MapSharer_HandleMapUploadFailed), e);

        private void MapSharer_HandleMapUploadFailed(MapEventArgs e)
        {
            if (channel == null || !IsHost)
                return;

            Map map = e.Map;
            attemptedMapUploads.Add(map.SHA1);

            AddNotice("Uploading map " + map.Name + " to the CnCNet map database failed.");
            if (map == Map)
            {
                AddNotice("You need to change the map or some players won't be able to participate in this match.");
                channel.SendCTCPMessage(MAP_SHARING_FAIL_MESSAGE + " " + map.SHA1, QueuedMessageType.SYSTEM_MESSAGE, 9);
            }
        }

        private void MapSharer_MapUploadComplete(object sender, MapEventArgs e) =>
            WindowManager.AddCallback(new Action<MapEventArgs>(MapSharer_HandleMapUploadComplete), e);

        private void MapSharer_HandleMapUploadComplete(MapEventArgs e)
        {
            if (channel == null || !IsHost)
                return;

            attemptedMapUploads.Add(e.Map.SHA1);

            AddNotice("Uploading map " + e.Map.Name + " to the CnCNet map database complete.");
            if (e.Map == Map)
            {
                channel.SendCTCPMessage(MAP_SHARING_DOWNLOAD_REQUEST + " " + Map.SHA1, QueuedMessageType.SYSTEM_MESSAGE, 9);
            }
        }

        /// <summary>
        /// Handles a map upload request sent by a player.
        /// </summary>
        /// <param name="sender">The sender of the request.</param>
        /// <param name="mapSHA1">The SHA1 of the requested map.</param>
        private void HandleMapUploadRequest(string sender, string mapSHA1)
        {
            Map map = Map;

            if (!IsHost || channel == null || map == null || map.SHA1 != mapSHA1 ||
                !MapSharer.IsValidMapSHA1(mapSHA1) || !Players.Any(player => player.Name == sender))
            {
                return;
            }

            if (map.Official)
            {
                AddNotice(string.Format("{0} doesn't have the map '{1}' on their local installation. " +
                    "The map needs to be changed or {0} is unable to participate in the match.",
                    sender, map.Name));
                return;
            }

            if (attemptedMapUploads.Contains(mapSHA1))
                return;

            AddNotice(string.Format("{0} doesn't have the map '{1}' on their local installation. " +
                "Attempting to upload the map to the CnCNet map database.",
                sender, map.Name));

            MapSharer.UploadMap(map, localGame);
        }

        /// <summary>
        /// Handles a map transfer failure message sent by either the player or the game host.
        /// </summary>
        private void HandleMapTransferFailMessage(string sender, string sha1)
        {
            if (!MapSharer.IsValidMapSHA1(sha1))
                return;

            if (sender == hostName)
            {
                if (mapDownloadState == MapDownloadState.None || !CanDownloadSelectedMap(sha1) ||
                    hostMapUploadState == HostMapUploadState.Failed)
                    return;

                hostMapUploadState = HostMapUploadState.Failed;
                AddNotice("The game host failed to upload the map to the CnCNet map database.");
                if (mapDownloadState == MapDownloadState.WaitingForUpload)
                {
                    mapDownloadState = MapDownloadState.Failed;
                    mapSharingConfirmationPanel.SetFailedStatus();
                }
                return;
            }

            if (lastMapSHA1 == sha1)
            {
                if (!IsHost)
                {
                    AddNotice(sender + " has failed to download the map from the CnCNet map database. " +
                        "The host needs to change the map or " + sender + " won't be able to participate in this match.");
                }
                else
                {
                    AddNotice(sender + " has failed to download the map from the CnCNet map database. " +
                        "You need to change the map or " + sender + " won't be able to participate in this match.");
                }
            }
        }

        private void HandleMapDownloadRequest(string sender, string sha1)
        {
            if (sender != hostName || !MapSharer.IsValidMapSHA1(sha1) || !CanDownloadSelectedMap(sha1) ||
                mapDownloadState == MapDownloadState.None || mapDownloadState == MapDownloadState.Failed)
            {
                return;
            }

            hostMapUploadState = HostMapUploadState.Available;
            if (mapDownloadState == MapDownloadState.WaitingForUpload)
                StartMapDownload(retry: true);
        }

        private void HandleMapSharingBlockedMessage(string sender)
        {
            AddNotice("The selected map doesn't exist on " + sender + "'s installation, and they " +
                "have map sharing disabled in settings. The game host needs to change to a non-custom map or " +
                "they will be unable to participate in this match.");
        }

        #endregion

        #region Game broadcasting logic

        /// <summary>
        /// Lowers the time until the next game broadcasting message.
        /// </summary>
        private void AccelerateGameBroadcasting() =>
            gameBroadcastTimer.Accelerate(TimeSpan.FromSeconds(GAME_BROADCAST_ACCELERATION));

        private void BroadcastGame()
        {
            Channel broadcastChannel = connectionManager.FindChannel(gameCollection.GetGameBroadcastingChannelNameFromIdentifier(localGame));

            if (broadcastChannel == null)
                return;

            if (ProgramConstants.IsInGame && broadcastChannel.Users.Count > 500)
                return;

            if (GameMode == null || Map == null)
                return;

            StringBuilder sb = new StringBuilder("GAME ");
            sb.Append(ProgramConstants.CNCNET_PROTOCOL_REVISION);
            sb.Append(";");
            sb.Append(ProgramConstants.GAME_VERSION);
            sb.Append(";");
            sb.Append(playerLimit);
            sb.Append(";");
            sb.Append(channel.ChannelName);
            sb.Append(";");
            sb.Append(channel.UIName);
            sb.Append(";");
            if (Locked)
                sb.Append("1");
            else
                sb.Append("0");
            sb.Append(Convert.ToInt32(isCustomPassword));
            sb.Append(Convert.ToInt32(closed));
            sb.Append("0"); // IsLoadedGame
            sb.Append("0"); // IsLadder
            sb.Append(";");
            foreach (PlayerInfo pInfo in Players)
            {
                sb.Append(pInfo.Name);
                sb.Append(",");
            }

            sb.Remove(sb.Length - 1, 1);
            sb.Append(";");
            sb.Append(Map.Name);
            sb.Append(";");
            sb.Append(GameMode.UIName);
            sb.Append(";");
            sb.Append(TunnelHandler.GetTunnelAddress(tunnelHandler.CurrentTunnel));
            sb.Append(";");
            sb.Append(0); // LoadedGameId

            broadcastChannel.SendCTCPMessage(sb.ToString(), QueuedMessageType.SYSTEM_MESSAGE, 20);
        }

        #endregion

        public override string GetSwitchName() => "Game Lobby";
    }
}
