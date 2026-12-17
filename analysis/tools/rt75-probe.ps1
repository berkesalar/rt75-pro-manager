<#
.SYNOPSIS
  Read-only probe for the YUNZII RT75 PRO (Rongyuan RY5088 firmware).

.DESCRIPTION
  Finds the keyboard's vendor configuration interface (USB VID 0x3151) and asks it
  a few questions: identity / firmware version, active profile, LED settings,
  polling rate and feature list. It never sends a SET/write opcode: every packet
  passes through an allow-list enforced inside the compiled helper below, and any
  other opcode throws before anything reaches the device.

  Works over the USB cable (PID 0x5030, recommended) or through the 2.4 GHz
  receiver (PID 0x5038). Through the receiver it also uses the receiver-local
  commands 0xF7 (status), 0xF6 (pick relay target: keyboard) and 0xFC (fetch the
  relayed reply); these only steer the receiver and store nothing.

  Protocol references:
    https://github.com/echtzeit-solutions/monsgeek-akko-linux/blob/main/docs/PROTOCOL.md
    https://github.com/dniminenn/sharkfin/blob/master/docs/PROTOCOL.md

.PARAMETER ListOnly
  Only list matching HID interfaces; send nothing to the keyboard.

.PARAMETER Timing
  Receiver only: also ask for the identity 40 times and report how long the radio
  takes. Uses the same read-only commands.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\rt75-probe.ps1
  powershell -ExecutionPolicy Bypass -File .\rt75-probe.ps1 -ListOnly
#>
param([switch]$ListOnly, [switch]$Timing)

$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public class RyInterface {
    public string Path;
    public ushort Vid, Pid, UsagePage, Usage, FeatureLen, InputLen;
}

public static class RyHid {
    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }
    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
            NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS c);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int len);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int len);
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devinfo, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA d);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int req, IntPtr devinfo);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string n, uint acc, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);

    // The only opcodes this tool will ever put on the wire.
    // 0x80 revision, 0x83 report rate, 0x84 profile, 0x87 LED params, 0x8F identify, 0xE6 feature list
    // (all GETs, same opcode in both Rongyuan command families), plus receiver-local
    // 0xF6 relay target, 0xF7 status, 0xFC fetch relayed reply.
    static readonly byte[] Allowed = { 0x80, 0x83, 0x84, 0x87, 0x8F, 0xE6, 0xF6, 0xF7, 0xFC };

    public static List<RyInterface> Find(ushort vid) {
        var list = new List<RyInterface>();
        Guid g; HidD_GetHidGuid(out g);
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
        try {
            for (int i = 0; ; i++) {
                var d = new SP_DEVICE_INTERFACE_DATA(); d.cbSize = Marshal.SizeOf(d);
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                int req;
                SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                IntPtr buf = Marshal.AllocHGlobal(req);
                string path;
                try {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref d, buf, req, out req, IntPtr.Zero)) continue;
                    path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                } finally { Marshal.FreeHGlobal(buf); }

                using (var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
                    if (h.IsInvalid) continue;
                    var a = new HIDD_ATTRIBUTES(); a.Size = Marshal.SizeOf(a);
                    if (!HidD_GetAttributes(h, ref a) || a.VendorID != vid) continue;
                    IntPtr pp;
                    if (!HidD_GetPreparsedData(h, out pp)) continue;
                    HIDP_CAPS c;
                    try { HidP_GetCaps(pp, out c); } finally { HidD_FreePreparsedData(pp); }
                    var r = new RyInterface();
                    r.Path = path; r.Vid = a.VendorID; r.Pid = a.ProductID;
                    r.UsagePage = c.UsagePage; r.Usage = c.Usage;
                    r.FeatureLen = c.FeatureReportByteLength; r.InputLen = c.InputReportByteLength;
                    list.Add(r);
                }
            }
        } finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    public static SafeFileHandle Open(string path) {
        var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not open " + path);
        return h;
    }

    // Sends one 64-byte command (report ID 0 prepended) with the Bit7 checksum.
    public static void Send(SafeFileHandle h, int featureLen, byte[] cmd) {
        if (cmd == null || cmd.Length == 0 || Array.IndexOf(Allowed, cmd[0]) < 0)
            throw new InvalidOperationException("Refusing to send opcode outside the read-only allow-list.");
        var buf = new byte[featureLen];
        Array.Copy(cmd, 0, buf, 1, Math.Min(cmd.Length, featureLen - 1));
        int sum = 0;
        for (int i = 1; i <= 7; i++) sum += buf[i];
        buf[8] = (byte)(0xFF - (sum & 0xFF));
        if (!HidD_SetFeature(h, buf, buf.Length))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "SetFeature failed");
    }

    // Reads one feature report; returns the 64 payload bytes (report ID stripped).
    public static byte[] Read(SafeFileHandle h, int featureLen) {
        var buf = new byte[featureLen];
        if (!HidD_GetFeature(h, buf, buf.Length))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "GetFeature failed");
        var r = new byte[featureLen - 1];
        Array.Copy(buf, 1, r, 0, r.Length);
        return r;
    }

    // Cable: send, then read until the opcode is echoed.
    public static byte[] QueryWired(SafeFileHandle h, int featureLen, byte op) {
        for (int attempt = 0; attempt < 4; attempt++) {
            Send(h, featureLen, new byte[] { op });
            Thread.Sleep(60 + attempt * 60);
            var r = Read(h, featureLen);
            if (r[0] == op) return r;
        }
        return null;
    }

    static byte[] Status(SafeFileHandle h, int featureLen) {
        Send(h, featureLen, new byte[] { 0xF7 });
        Thread.Sleep(20);
        return Read(h, featureLen);
    }

    public static byte[] ReceiverStatus(SafeFileHandle h, int featureLen) { return Status(h, featureLen); }

    // Receiver: wait until it accepts a relay, target the keyboard, send, wait for the reply, fetch it.
    public static byte[] QueryRelayed(SafeFileHandle h, int featureLen, byte op) {
        for (int i = 0; i < 5 && Status(h, featureLen)[5] != 1; i++) Thread.Sleep(100);
        Send(h, featureLen, new byte[] { 0xF6, 10 });
        Thread.Sleep(80);
        Send(h, featureLen, new byte[] { op });
        bool ready = false;
        for (int i = 0; i < 8 && !ready; i++) { Thread.Sleep(100); ready = Status(h, featureLen)[0] == 1; }
        if (!ready) return null;
        Send(h, featureLen, new byte[] { 0xFC });
        Thread.Sleep(20);
        var r = Read(h, featureLen);
        return r[0] == op ? r : null;
    }

    // One question through the receiver without any fixed pauses. Returns milliseconds: until the receiver took the question,
    // until it was ready for the next one, and until the answer was there. -1 means not within a second.
    public static double[] TimeRelayed(SafeFileHandle h, int featureLen, byte op) {
        var t = new double[] { -1, -1, -1 };
        Send(h, featureLen, new byte[] { 0xF6, 10 });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Send(h, featureLen, new byte[] { op });
        t[0] = clock.Elapsed.TotalMilliseconds;
        while (clock.ElapsedMilliseconds < 1000 && (t[1] < 0 || t[2] < 0)) {
            Send(h, featureLen, new byte[] { 0xF7 });
            var s = Read(h, featureLen);
            double now = clock.Elapsed.TotalMilliseconds;
            if (t[1] < 0 && s[5] == 1) t[1] = now;
            if (t[2] < 0 && s[0] == 1) t[2] = now;
            Thread.Sleep(1);
        }
        if (t[2] >= 0) {
            Send(h, featureLen, new byte[] { 0xFC });
            if (Read(h, featureLen)[0] != op) t[2] = -1;
        }
        return t;
    }
}
'@

function Format-Hex([byte[]]$b, [int]$n = 24) {
    if ($null -eq $b) { return '(no reply)' }
    ($b[0..([Math]::Min($n, $b.Length) - 1)] | ForEach-Object { $_.ToString('X2') }) -join ' '
}

$log = New-Object System.Collections.Generic.List[string]
function Say([string]$s) { Write-Host $s; $log.Add($s) }

$all = [RyHid]::Find(0x3151)
Say ("Found {0} HID collection(s) with vendor ID 0x3151:" -f $all.Count)
foreach ($i in $all) {
    Say ("  PID 0x{0:X4}  usage page 0x{1:X4} usage 0x{2:X2}  feature {3,2} B  input {4,2} B" -f $i.Pid, $i.UsagePage, $i.Usage, $i.FeatureLen, $i.InputLen)
}

# The config channel is the vendor-page collection with a 64-byte (+ID) feature report.
$target = $all | Where-Object { $_.UsagePage -ge 0xFF00 -and $_.FeatureLen -eq 65 } |
    Sort-Object @{ Expression = { if ($_.Pid -eq 0x5030) { 0 } else { 1 } } } | Select-Object -First 1

if (-not $target) {
    Say 'No Rongyuan configuration interface found. Is the keyboard plugged in (cable or receiver)?'
    exit 1
}

$wired = ($target.Pid -eq 0x5030)
Say ("Using PID 0x{0:X4} ({1})" -f $target.Pid, $(if ($wired) { 'USB cable' } else { '2.4 GHz receiver' }))

if ($ListOnly) { Say 'ListOnly: nothing was sent.'; exit 0 }

$h = [RyHid]::Open($target.Path)
try {
    $len = [int]$target.FeatureLen

    if (-not $wired) {
        $st = [RyHid]::ReceiverStatus($h, $len)
        Say ''
        Say ("Receiver status (0xF7): {0}" -f (Format-Hex $st 9))
        Say ("  keyboard battery {0}%, keyboard {1}" -f $st[1], $(if ($st[5] -eq 1) { 'ready' } else { 'NOT READY - press a key to wake it, then rerun' }))
        Say ("  byte 3 is {0}: charging according to one source, offline according to another" -f $st[3])
    }

    $queries = [ordered]@{
        0x8F = 'Identify (device ID + firmware)'
        0x80 = 'Revision'
        0x84 = 'Active profile'
        0x87 = 'LED parameters'
        0x83 = 'Polling rate'
        0xE6 = 'Feature list'
    }
    $replies = @{}
    Say ''
    foreach ($q in $queries.GetEnumerator()) {
        $op = $q.Key
        $r = if ($wired) { [RyHid]::QueryWired($h, $len, [byte]$op) } else { [RyHid]::QueryRelayed($h, $len, [byte]$op) }
        # A reply that is just our own request (opcode, zeros, our checksum) means the firmware didn't answer it.
        $echo = $r -and ($r[7] -eq (0xFF - $op)) -and (($r[1..6] | Measure-Object -Sum).Sum -eq 0)
        if ($echo) { $r = $null }
        $replies[$op] = $r
        Say ("0x{0:X2} {1,-32} {2}" -f $op, $q.Value, $(if ($echo) { '(not answered: request echoed back)' } else { Format-Hex $r }))
        Start-Sleep -Milliseconds 120
    }

    if ($Timing -and -not $wired) {
        $runs = @(1..40 | ForEach-Object { , [RyHid]::TimeRelayed($h, $len, 0x8F) })
        Say ''
        Say '--- Radio timing, 40 questions, in ms ---'
        foreach ($c in @(@(0, 'question handed over'), @(1, 'ready for the next one'), @(2, 'answer there'))) {
            $ms = @($runs | ForEach-Object { $_[$c[0]] } | Where-Object { $_ -ge 0 } | Sort-Object)
            if ($ms.Count) {
                Say ("{0,-24} shortest {1,6:N1}   middle {2,6:N1}   longest {3,6:N1}   missing {4}" -f $c[1], $ms[0], $ms[[int][Math]::Floor($ms.Count / 2)], $ms[-1], (40 - $ms.Count))
            } else { Say ("{0,-24} never" -f $c[1]) }
        }
    }

    Say ''
    Say '--- Interpretation ---'
    $id = $replies[0x8F]
    if ($id) {
        $devId = [BitConverter]::ToUInt32($id, 1)
        $fw = ([int]$id[8] -shl 8) -bor [int]$id[7]
        Say ("Device ID: {0}   firmware: 0x{1:X4}" -f $devId, $fw)
        switch ($devId) {
            2445 { Say '  -> RT75 PRO, revision ry5088_mk825_jp_8k_1k (RY5088, gen2 command set).' }
            2865 { Say '  -> RT75 PRO, revision ry5088_zmd_k982d_3m_8k_1k (RY5088, gen2 command set).' }
            3100 { Say '  -> RT75 PRO, revision ry5088_nopita_mk825_3m_8k (RY5088, gen2 command set).' }
            3755 { Say '  -> RT75 PRO white, revision ry5088_zdm_k982drt75pro_white_3m_8k_8k (RY5088, gen2 command set).' }
            default { Say '  -> Not an RT75 PRO revision in sharkfin''s device database (2445, 2865, 3100, 3755).' }
        }
    } else {
        Say 'No identify reply: the keyboard is not answering the documented protocol on this channel.'
    }
    $led = $replies[0x87]
    if ($led) { Say ("LED: mode {0}, raw params {1}" -f $led[1], (Format-Hex $led[1..8] 8)) }
    $fl = $replies[0xE6]
    if ($fl) { Say ("Feature list status byte: 0x{0:X2} ({1})" -f $fl[1], $(if ($fl[1] -eq 0xAA) { 'ok' } else { 'unexpected' })) }
}
finally { $h.Dispose() }

$out = Join-Path $PSScriptRoot ('rt75-probe-{0:yyyyMMdd-HHmmss}.txt' -f (Get-Date))
$log | Out-File -Encoding utf8 $out
Write-Host ''
Write-Host "Saved to $out"
