using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Providers;

namespace APIDeskUI.Core.Models;

// Pengaturan utama aplikasi yang disimpan di data/settings.json
public sealed class AppSettings
{
    // Profil provider & model default yang aktif
    public string ActiveProviderProfileId { get; set; } = string.Empty;
    public string ActiveModelId { get; set; } = string.Empty;

    // Mode default composer (Agent penuh atau ChatOnly)
    public AgentMode DefaultAgentMode { get; set; } = AgentMode.Agent;

    // Kebijakan persetujuan eksekusi tool default (aman: AskEveryTime)
    public ToolApprovalPolicy ApprovalPolicy { get; set; } = ToolApprovalPolicy.AskEveryTime;

    // Parameter inferensi default global & daftar preset System Prompt
    public ModelParameters DefaultParameters { get; set; } = new();
    public List<SystemPromptPreset> SystemPromptPresets { get; set; } = SystemPromptPreset.CreateDefaults();

    // Tampilkan modal setup terpandu otomatis saat startup jika belum ada profil/API key aktif
    public bool ShowSetupModalOnStartup { get; set; } = true;

    // Simpan state panel Live Logs bawah terbuka atau tertutup
    public bool ShowLiveLogsDrawer { get; set; } = false;

    // Daftar workspace tersimpan milik pengguna
    public List<WorkspaceItem> Workspaces { get; set; } = [];
    public string ActiveWorkspaceId { get; set; } = string.Empty;

    // Direktori tambahan yang diizinkan untuk akses built-in coding tools
    public List<string> AdditionalDirectories { get; set; } = [];

    // Notifikasi desktop & suara native Windows (default: aktif hanya saat jendela tidak fokus)
    public bool EnableDesktopNotifications { get; set; } = true;
    public bool EnableNotificationSound { get; set; } = true;
    public bool NotifyOnlyWhenUnfocused { get; set; } = true;

    // Otomatis memeriksa pembaruan APIDeskUI saat startup
    public bool AutoCheckUpdatesOnStartup { get; set; } = true;

    // Paksa animasi, transisi, & streaming UI tetap mulus meski "Animation effects" Windows dimatikan (mutually exclusive dengan ReducedMotion)
    public bool ForceSmoothAnimations { get; set; } = true;
    public bool ReducedMotion { get; set; } = false;
}
