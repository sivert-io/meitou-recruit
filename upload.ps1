# Sends a mod to the Steam Workshop through the Steam that is already running, so nobody signs in and Steam stays online.
# publish.ps1 calls this in its own process: Steam shows Kenshi as running until that process ends.
# It uses the steam_api64.dll that comes with Kenshi. Windows only.
param(
    [string]$Item = "0",       # Workshop id, or 0 for a new item
    [string]$Content = "",     # folder to send, empty to leave the files alone
    [string]$Preview = "",     # picture, empty to leave it alone
    [string]$TitleFile = "",
    [string]$DescriptionFile = "",
    [string]$NoteFile = "",
    [string]$Pictures = "",    # pictures to add at the top of the page, with | between them
    [int]$Visibility = -1,     # 0 public, 2 private, -1 to leave it alone
    [string]$Kenshi = "",
    [switch]$Check             # only look the item up, change nothing
)
$ErrorActionPreference = "Stop"

if (-not [Environment]::Is64BitProcess) { Write-Host "Run this in 64-bit PowerShell." -ForegroundColor Red; exit 1 }
if (-not $Kenshi) {
    $steam = (Get-ItemProperty "HKCU:\Software\Valve\Steam" -ErrorAction SilentlyContinue).SteamPath
    $folders = @($steam)
    $list = Join-Path $steam "steamapps\libraryfolders.vdf"
    if (Test-Path $list) { $folders += Select-String $list -Pattern '"path"\s+"([^"]+)"' | ForEach-Object { $_.Matches[0].Groups[1].Value -replace '\\\\', '\' } }
    $Kenshi = $folders | ForEach-Object { Join-Path $_ "steamapps\common\Kenshi" } | Where-Object { Test-Path (Join-Path $_ "steam_api64.dll") } | Select-Object -First 1
}
if (-not $Kenshi -or -not (Test-Path (Join-Path $Kenshi "steam_api64.dll"))) { Write-Host "Kenshi wasn't found. Pass its folder with -Kenshi." -ForegroundColor Red; exit 1 }

Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class WorkshopUpload
{
    const string Lib = "steam_api64";
    const CallingConvention C = CallingConvention.Cdecl;
    const uint App = 233860;

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string path);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_IsSteamRunning();
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_Init();
    [DllImport(Lib, CallingConvention = C)] static extern void SteamAPI_Shutdown();
    [DllImport(Lib, CallingConvention = C)] static extern void SteamAPI_RunCallbacks();
    [DllImport(Lib, CallingConvention = C)] static extern int SteamAPI_GetHSteamPipe();
    [DllImport(Lib, CallingConvention = C)] static extern int SteamAPI_GetHSteamUser();
    [DllImport(Lib, CallingConvention = C)] static extern IntPtr SteamInternal_CreateInterface([MarshalAs(UnmanagedType.LPStr)] string version);
    [DllImport(Lib, CallingConvention = C)] static extern IntPtr SteamAPI_ISteamClient_GetISteamUGC(IntPtr client, int user, int pipe, [MarshalAs(UnmanagedType.LPStr)] string version);
    [DllImport(Lib, CallingConvention = C)] static extern IntPtr SteamAPI_ISteamClient_GetISteamUtils(IntPtr client, int pipe, [MarshalAs(UnmanagedType.LPStr)] string version);
    [DllImport(Lib, CallingConvention = C)] static extern IntPtr SteamAPI_ISteamClient_GetISteamUser(IntPtr client, int user, int pipe, [MarshalAs(UnmanagedType.LPStr)] string version);
    [DllImport(Lib, CallingConvention = C)] static extern ulong SteamAPI_ISteamUser_GetSteamID(IntPtr self);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUtils_IsAPICallCompleted(IntPtr self, ulong call, out byte failed);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUtils_GetAPICallResult(IntPtr self, ulong call, byte[] result, int size, int kind, out byte failed);
    [DllImport(Lib, CallingConvention = C)] static extern ulong SteamAPI_ISteamUGC_CreateQueryUGCDetailsRequest(IntPtr self, ulong[] ids, uint count);
    [DllImport(Lib, CallingConvention = C)] static extern ulong SteamAPI_ISteamUGC_SendQueryUGCRequest(IntPtr self, ulong query);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUGC_GetQueryUGCResult(IntPtr self, ulong query, uint index, byte[] details);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUGC_ReleaseQueryUGCRequest(IntPtr self, ulong query);
    [DllImport(Lib, CallingConvention = C)] static extern ulong SteamAPI_ISteamUGC_CreateItem(IntPtr self, uint app, int type);
    [DllImport(Lib, CallingConvention = C)] static extern ulong SteamAPI_ISteamUGC_StartItemUpdate(IntPtr self, uint app, ulong id);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUGC_SetItemTitle(IntPtr self, ulong update, byte[] text);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUGC_SetItemDescription(IntPtr self, ulong update, byte[] text);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUGC_SetItemVisibility(IntPtr self, ulong update, int visibility);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUGC_SetItemContent(IntPtr self, ulong update, byte[] folder);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUGC_SetItemPreview(IntPtr self, ulong update, byte[] file);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUGC_AddItemPreviewFile(IntPtr self, ulong update, byte[] file, int kind);
    [DllImport(Lib, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] static extern bool SteamAPI_ISteamUGC_SetReturnAdditionalPreviews(IntPtr self, ulong query, [MarshalAs(UnmanagedType.I1)] bool on);
    [DllImport(Lib, CallingConvention = C)] static extern uint SteamAPI_ISteamUGC_GetQueryUGCNumAdditionalPreviews(IntPtr self, ulong query, uint index);
    [DllImport(Lib, CallingConvention = C)] static extern ulong SteamAPI_ISteamUGC_SubmitItemUpdate(IntPtr self, ulong update, byte[] note);
    [DllImport(Lib, CallingConvention = C)] static extern int SteamAPI_ISteamUGC_GetItemUpdateProgress(IntPtr self, ulong update, out ulong done, out ulong total);

    static readonly string[] Steps = { "", "Preparing settings", "Preparing files", "Uploading files", "Uploading picture", "Saving changes" };

    static byte[] Text(string s) { return Encoding.UTF8.GetBytes(s + "\0"); }

    static string Reason(int result)
    {
        switch (result)
        {
            case 2: return "Steam said no without a reason (2)";
            case 3: return "Steam has no connection (3)";
            case 8: return "Steam didn't accept one of the values, like a text that's too long (8)";
            case 9: return "the item or a file wasn't found (9)";
            case 15: return "this Steam account may not change that item (15)";
            case 16: return "Steam took too long (16)";
            case 21: return "Steam isn't signed in (21)";
            case 25: return "the picture is too big, 1 MB is the limit (25)";
            default: return "Steam error " + result;
        }
    }

    static byte[] Wait(IntPtr ugc, IntPtr utils, ulong call, int size, int kind, int seconds, ulong update)
    {
        if (call == 0) throw new Exception("Steam didn't take the request.");
        var clock = Stopwatch.StartNew();
        int step = 0;
        byte failed;
        while (!SteamAPI_ISteamUtils_IsAPICallCompleted(utils, call, out failed))
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception("Steam didn't answer within " + seconds + " seconds.");
            SteamAPI_RunCallbacks();
            if (update != 0)
            {
                ulong done, total;
                int now = SteamAPI_ISteamUGC_GetItemUpdateProgress(ugc, update, out done, out total);
                if (now != step && now > 0 && now < Steps.Length) Console.WriteLine(Steps[now] + "...");
                step = now;
            }
            Thread.Sleep(50);
        }
        var result = new byte[size];
        if (!SteamAPI_ISteamUtils_GetAPICallResult(utils, call, result, size, kind, out failed) || failed != 0) throw new Exception("Steam lost the request.");
        return result;
    }

    static string Read(byte[] b, int at, int max)
    {
        int end = Array.IndexOf(b, (byte)0, at, max);
        return Encoding.UTF8.GetString(b, at, (end < 0 ? at + max : end) - at);
    }

    /// Returns the item's id
    public static ulong Run(string kenshi, ulong id, string content, string preview, string title, string description, string note, string pictures, int visibility, bool check)
    {
        Environment.SetEnvironmentVariable("SteamAppId", App.ToString());
        Environment.SetEnvironmentVariable("SteamGameId", App.ToString());
        if (LoadLibrary(Path.Combine(kenshi, "steam_api64.dll")) == IntPtr.Zero) throw new Exception("Kenshi's steam_api64.dll couldn't be loaded.");
        if (!SteamAPI_IsSteamRunning()) throw new Exception("Start Steam and sign in first.");
        if (!SteamAPI_Init()) throw new Exception("Steam didn't let this in. Is it signed in to the account that owns Kenshi?");
        try
        {
            int pipe = SteamAPI_GetHSteamPipe(), user = SteamAPI_GetHSteamUser();
            IntPtr client = SteamInternal_CreateInterface("SteamClient017");
            if (client == IntPtr.Zero) throw new Exception("Steam's client interface is missing.");
            IntPtr ugc = SteamAPI_ISteamClient_GetISteamUGC(client, user, pipe, "STEAMUGC_INTERFACE_VERSION008");
            IntPtr utils = SteamAPI_ISteamClient_GetISteamUtils(client, pipe, "SteamUtils008");
            IntPtr me = SteamAPI_ISteamClient_GetISteamUser(client, user, pipe, "SteamUser019");
            if (ugc == IntPtr.Zero || utils == IntPtr.Zero || me == IntPtr.Zero) throw new Exception("Steam's Workshop interface is missing.");

            if (id != 0)
            {
                ulong query = SteamAPI_ISteamUGC_CreateQueryUGCDetailsRequest(ugc, new[] { id }, 1);
                SteamAPI_ISteamUGC_SetReturnAdditionalPreviews(ugc, query, true);
                Wait(ugc, utils, SteamAPI_ISteamUGC_SendQueryUGCRequest(ugc, query), 24, 3401, 60, 0);
                var d = new byte[16384];
                bool found = SteamAPI_ISteamUGC_GetQueryUGCResult(ugc, query, 0, d);
                uint shown = SteamAPI_ISteamUGC_GetQueryUGCNumAdditionalPreviews(ugc, query, 0);
                SteamAPI_ISteamUGC_ReleaseQueryUGCRequest(ugc, query);
                if (!found || BitConverter.ToUInt64(d, 0) != id) throw new Exception("Workshop item " + id + " wasn't found.");
                int state = BitConverter.ToInt32(d, 8);
                if (state != 1) throw new Exception("Workshop item " + id + ": " + Reason(state));
                // id 8, result 4, type 4, two app ids 8, title 129, description 8000, 3 to line up
                bool mine = BitConverter.ToUInt64(d, 8160) == SteamAPI_ISteamUser_GetSteamID(me);
                Console.WriteLine("Found " + Read(d, 24, 129) + (mine ? ", yours" : ", not yours"));
                if (!mine) throw new Exception("The Steam that's running is signed in to another account.");
                Console.WriteLine("Pictures at the top: " + shown);
                if (pictures != "" && shown > 0) throw new Exception("The page already has pictures at the top, so they would show twice. Remove them on Steam first.");
            }
            if (check) return id;

            if (id == 0)
            {
                var made = Wait(ugc, utils, SteamAPI_ISteamUGC_CreateItem(ugc, App, 0), 24, 3403, 60, 0);
                if (BitConverter.ToInt32(made, 0) != 1) throw new Exception("No new item: " + Reason(BitConverter.ToInt32(made, 0)));
                id = BitConverter.ToUInt64(made, 8);
                Console.WriteLine("Made item " + id);
                Created = id;
            }

            ulong update = SteamAPI_ISteamUGC_StartItemUpdate(ugc, App, id);
            if (title != "" && !SteamAPI_ISteamUGC_SetItemTitle(ugc, update, Text(title))) throw new Exception("Steam didn't take the title.");
            if (description != "" && !SteamAPI_ISteamUGC_SetItemDescription(ugc, update, Text(description))) throw new Exception("Steam didn't take the description. 8000 bytes is the limit.");
            if (visibility >= 0 && !SteamAPI_ISteamUGC_SetItemVisibility(ugc, update, visibility)) throw new Exception("Steam didn't take the visibility.");
            if (content != "" && !SteamAPI_ISteamUGC_SetItemContent(ugc, update, Text(content))) throw new Exception("Steam didn't take the files.");
            if (preview != "" && !SteamAPI_ISteamUGC_SetItemPreview(ugc, update, Text(preview))) throw new Exception("Steam didn't take the picture.");
            foreach (string file in pictures.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                if (!SteamAPI_ISteamUGC_AddItemPreviewFile(ugc, update, Text(file), 0)) throw new Exception("Steam didn't take " + Path.GetFileName(file) + ".");
            var sent = Wait(ugc, utils, SteamAPI_ISteamUGC_SubmitItemUpdate(ugc, update, note == "" ? null : Text(note)), 8, 3404, 600, update);
            if (BitConverter.ToInt32(sent, 0) != 1) throw new Exception("Not uploaded: " + Reason(BitConverter.ToInt32(sent, 0)));
            if (sent[4] != 0) Console.WriteLine("Steam wants you to accept the Workshop agreement on the item's page before others can see it.");
            return id;
        }
        finally { SteamAPI_Shutdown(); }
    }

    /// A new item's id, also when the upload after it fails
    public static ulong Created;
}
'@

function Read-Text([string]$path) { if ($path) { [IO.File]::ReadAllText($path).Trim() } else { "" } }
try {
    $id = [WorkshopUpload]::Run($Kenshi, [uint64]$Item, $Content, $Preview, (Read-Text $TitleFile), (Read-Text $DescriptionFile), (Read-Text $NoteFile), $Pictures, $Visibility, [bool]$Check)
    if (-not $Check) { Write-Output "ITEM $id" }
    exit 0
} catch {
    $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }
    if ([WorkshopUpload]::Created -ne 0) { Write-Output "ITEM $([WorkshopUpload]::Created)" }
    Write-Host $e.Message -ForegroundColor Red
    exit 1
}
