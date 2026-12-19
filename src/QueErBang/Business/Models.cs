using System;
using System.Collections.Generic;
using System.ComponentModel;
using Newtonsoft.Json;

namespace QueErBang.Business
{
    public enum VoiceMode
    {
        PushToTalk = 0,
        VoiceActivation = 1
    }

    /// <summary>A saved server entry. Password is stored encrypted with Windows DPAPI (current user).</summary>
    public sealed class ServerProfile
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; } = 9987;
        public string Nickname { get; set; } = string.Empty;
        /// <summary>Base64 DPAPI blob. Empty when no password is saved.</summary>
        public string PasswordCipher { get; set; } = string.Empty;

        [JsonIgnore]
        public string Password { get; set; } = string.Empty;

        [JsonIgnore]
        public string Endpoint => Host + ":" + Port;
    }

    public sealed class AppSettings
    {
        public string InputDeviceId { get; set; } = string.Empty;
        public string OutputDeviceId { get; set; } = string.Empty;
        public double MicGainPercent { get; set; } = 100;
        public double OutputVolumePercent { get; set; } = 100;
        public VoiceMode VoiceMode { get; set; } = VoiceMode.PushToTalk;
        public double VadThresholdDb { get; set; } = -45;
        public int VadHoldMs { get; set; } = 450;
        public int PttVirtualKey { get; set; } = 0x77; // F8
        public bool PttCtrl { get; set; }
        public bool PttAlt { get; set; }
        public bool PttShift { get; set; }
        public string PttDisplay { get; set; } = "F8";
        /// <summary>RNNoise neural noise suppression on captured microphone audio (enabled by default).</summary>
        public bool NoiseSuppression { get; set; } = true;
        /// <summary>Global toggle-mute hotkey (keyboard hook, works in any window); default Ctrl + M.</summary>
        public int MuteVirtualKey { get; set; } = 0x4D; // M
        public bool MuteCtrl { get; set; } = true;
        public bool MuteAlt { get; set; }
        public bool MuteShift { get; set; }
        public string MuteDisplay { get; set; } = "Ctrl + M";
        public string DefaultNickname { get; set; } = "雀儿棒用户";

        // Window placement and collapsible panel state (persisted between runs, clamped on restore).
        public double WindowWidth { get; set; } = 1200;
        public double WindowHeight { get; set; } = 760;
        public double? WindowLeft { get; set; }
        public double? WindowTop { get; set; }
        public bool WindowMaximized { get; set; }
        public bool ChatPanelOpen { get; set; } = true;
        public bool ChannelsCollapsed { get; set; }
    }

    public sealed class AppConfig
    {
        public AppSettings Settings { get; set; } = new AppSettings();
        public List<ServerProfile> Servers { get; set; } = new List<ServerProfile>();
        public Guid? LastServerId { get; set; }
        public string LastHost { get; set; } = string.Empty;
        public int LastPort { get; set; } = 9987;
        public string LastNickname { get; set; } = string.Empty;
    }

    public sealed class DeviceOption
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;

        public override string ToString() => Name;
    }

    public sealed class ChannelNode
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Depth { get; set; }
        public int Occupancy { get; set; }
        public bool HasPassword { get; set; }
        public bool IsCurrent { get; set; }
        public bool IsSubscribed { get; set; }
        public string Topic { get; set; } = string.Empty;
        /// <summary>Members currently in this channel, shown nested under the channel row (UI grouping).</summary>
        public List<UserInfo> Users { get; set; } = new List<UserInfo>();
    }

    public sealed class UserInfo : INotifyPropertyChanged
    {
        private bool speaking;
        private bool isSelected;

        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int ChannelId { get; set; }
        public string ChannelName { get; set; } = string.Empty;
        public bool IsSelf { get; set; }
        public bool InputMuted { get; set; }
        public bool OutputMuted { get; set; }
        public bool Away { get; set; }
        public string AwayMessage { get; set; } = string.Empty;
        public bool Recording { get; set; }
        public bool PrioritySpeaker { get; set; }
        public bool Commander { get; set; }
        public bool HasPasswordChannel { get; set; }
        public string Version { get; set; } = string.Empty;
        public string Platform { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string ClientType { get; set; } = string.Empty;
        public string Groups { get; set; } = string.Empty;
        public string Country { get; set; } = string.Empty;
        public string Uid { get; set; } = string.Empty;
        public string StatusSummary { get; set; } = string.Empty;

        /// <summary>True while this client is sending voice packets (UI-only, not persisted).</summary>
        [JsonIgnore]
        public bool Speaking
        {
            get => speaking;
            set
            {
                if (speaking == value) return;
                speaking = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Speaking)));
            }
        }

        /// <summary>True while this client's profile drawer is the active selection (UI-only).</summary>
        [JsonIgnore]
        public bool IsSelected
        {
            get => isSelected;
            set
            {
                if (isSelected == value) return;
                isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        [JsonIgnore]
        public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Substring(0, 1).ToUpperInvariant();

        [JsonIgnore]
        public string ChannelLabel => "频道 · " + ChannelName;

        [JsonIgnore]
        public string ClientLine
        {
            get
            {
                var v = (Version ?? string.Empty).Trim();
                var p = (Platform ?? string.Empty).Trim();
                if (v.Length == 0 && p.Length == 0) return "未知";
                if (p.Length == 0) return v;
                if (v.Length == 0) return p;
                return v + " · " + p;
            }
        }

        [JsonIgnore] public string GroupsDisplay => string.IsNullOrWhiteSpace(Groups) ? "—" : Groups;
        [JsonIgnore] public string DescriptionDisplay => string.IsNullOrWhiteSpace(Description) ? "—" : Description;
        [JsonIgnore] public string UidDisplay => string.IsNullOrWhiteSpace(Uid) ? "—" : Uid;
        [JsonIgnore] public string CountryDisplay => string.IsNullOrWhiteSpace(Country) ? "—" : Country;
        [JsonIgnore] public string AwayDisplay => Away ? (string.IsNullOrWhiteSpace(AwayMessage) ? "离开" : "离开 · " + AwayMessage) : string.Empty;

        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>A public chat entry shown in the channel chat panel.</summary>
    public sealed class ChatMessage
    {
        public string Time { get; set; } = string.Empty;
        public string Sender { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public bool IsSelf { get; set; }
        public bool IsServerBroadcast { get; set; }

        /// <summary>Local receive time, used to group consecutive messages from the same sender.</summary>
        [JsonIgnore]
        public DateTime ReceivedAt { get; set; }

        /// <summary>True when this message is a follow-up from the same sender and keeps only its bubble.</summary>
        [JsonIgnore]
        public bool IsContinuation { get; set; }

        [JsonIgnore]
        public string SenderLine => (string.IsNullOrWhiteSpace(Sender) ? "未知用户" : Sender) + (IsSelf ? "（我）" : string.Empty);

        [JsonIgnore]
        public string SenderInitial => string.IsNullOrWhiteSpace(Sender) ? "?" : Sender.Substring(0, 1).ToUpperInvariant();

        [JsonIgnore]
        public string OriginLine => IsServerBroadcast ? "服务器广播" : string.Empty;

        [JsonIgnore]
        public string SystemLine => (IsSelf ? "我" : (string.IsNullOrWhiteSpace(Sender) ? "服务器" : Sender)) + "：" + Text;
    }

    public sealed class ServerSnapshot
    {
        public string ServerName { get; set; } = string.Empty;
        public string ServerVersion { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public int OwnClientId { get; set; }
        public int CurrentChannelId { get; set; }
        public int MaxClients { get; set; }
        public List<ChannelNode> Channels { get; set; } = new List<ChannelNode>();
        public List<UserInfo> Users { get; set; } = new List<UserInfo>();
        /// <summary>Stable digest of visible snapshot fields; used to skip redundant UI updates.</summary>
        public string Signature { get; set; } = string.Empty;
    }
}