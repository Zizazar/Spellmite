using FishNet.Managing;
using FishNet.Transporting;
using GameJam.Localization;
using UnityEngine;
using UnityEngine.UI;

namespace Spellmite
{
    public sealed class MultiplayerArenaConnection : MonoBehaviour
    {
        [SerializeField] private NetworkManager networkManager;
        [SerializeField] private Button hostButton;
        [SerializeField] private Button joinButton;
        [SerializeField] private Button disconnectButton;
        [SerializeField] private LocText status;

        private bool hosting;

        private void Start()
        {
            hostButton.gameObject.SetActive(Application.platform != RuntimePlatform.WebGLPlayer);
            hostButton.onClick.AddListener(StartHost);
            joinButton.onClick.AddListener(StartClient);
            disconnectButton.onClick.AddListener(Disconnect);
            networkManager.ServerManager.OnServerConnectionState += OnServerState;
            networkManager.ClientManager.OnClientConnectionState += OnClientState;
            networkManager.ClientManager.OnAuthenticated += OnAuthenticated;
            SetStatus("multiplayer.disconnected", false);
        }

        private void OnDestroy()
        {
            if (networkManager == null)
                return;

            networkManager.ServerManager.OnServerConnectionState -= OnServerState;
            networkManager.ClientManager.OnClientConnectionState -= OnClientState;
            networkManager.ClientManager.OnAuthenticated -= OnAuthenticated;
        }

        private void StartHost()
        {
            hosting = true;
            SetStatus("multiplayer.connecting", true);
            if (networkManager.ServerManager.StartConnection())
                return;

            hosting = false;
            SetStatus("multiplayer.connection_failed", false);
        }

        private void StartClient()
        {
            SetStatus("multiplayer.connecting", true);
            if (networkManager.ClientManager.StartConnection())
                return;

            StopHost();
            SetStatus("multiplayer.connection_failed", false);
        }

        private void Disconnect()
        {
            StopHost();
            if (!networkManager.ClientManager.StopConnection())
                SetStatus("multiplayer.disconnected", false);
        }

        private void StopHost()
        {
            if (!hosting)
                return;

            hosting = false;
            networkManager.ServerManager.StopConnection(true);
        }

        private void OnServerState(ServerConnectionStateArgs args)
        {
            if (!hosting)
                return;

            if (args.ConnectionState == LocalConnectionState.Started)
                StartClient();
            else if (args.ConnectionState == LocalConnectionState.Stopped)
            {
                hosting = false;
                networkManager.ClientManager.StopConnection();
                SetStatus("multiplayer.connection_failed", false);
            }
        }

        private void OnClientState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState != LocalConnectionState.Stopped)
                return;

            StopHost();
            SetStatus("multiplayer.disconnected", false);
        }

        private void OnAuthenticated()
        {
            SetStatus("multiplayer.connected", true);
        }

        private void SetStatus(string key, bool connectionActive)
        {
            status.SetKey(key);
            hostButton.interactable = !connectionActive;
            joinButton.interactable = !connectionActive;
            disconnectButton.interactable = connectionActive;
        }
    }
}
