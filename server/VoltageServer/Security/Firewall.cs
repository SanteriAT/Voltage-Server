using System.Diagnostics;

namespace VoltageServer.Security;

/// <summary>
/// Windows Firewall helper. The only opening Voltage Server needs is its own TCP port,
/// for VoltageServer.exe only. Reading rules needs no admin rights;
/// changing them asks for permission through Windows (UAC).
/// </summary>
public static class Firewall
{
    public const string RuleName = "Voltage Server";

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "VoltageServer.exe");

    public enum State { Allowed, Missing, WrongPort, Unknown }

    /// <summary>Whether an enabled "Voltage Server" allow rule exists for this exe and port.</summary>
    public static State Check(int port)
    {
        try
        {
            var policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (policyType == null) return State.Unknown;
            dynamic policy = Activator.CreateInstance(policyType)!;
            var sawRule = false;
            foreach (dynamic rule in policy.Rules)
            {
                if ((string)rule.Name != RuleName) continue;
                sawRule = true;
                // Direction 1 = inbound, Action 1 = allow, Protocol 6 = TCP.
                if (!(bool)rule.Enabled || (int)rule.Direction != 1 || (int)rule.Action != 1 || (int)rule.Protocol != 6) continue;
                var app = (string?)rule.ApplicationName;
                if (app != null && !string.Equals(Path.GetFullPath(app), Path.GetFullPath(ExePath), StringComparison.OrdinalIgnoreCase)) continue;
                if ((string?)rule.LocalPorts == port.ToString()) return State.Allowed;
            }
            return sawRule ? State.WrongPort : State.Missing;
        }
        catch { return State.Unknown; }
    }

    /// <summary>
    /// Replaces any "Voltage Server" rule with one for <paramref name="port"/>, and removes the broad
    /// "voltageserver.exe" rules Windows creates by itself when it asks "Allow access?" (those allow
    /// every port, TCP and UDP). Shows the Windows admin prompt. Returns false if the user declined.
    /// </summary>
    public static bool Allow(int port)
    {
        var exe = ExePath;
        var add = $"netsh advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{exe}\" protocol=TCP localport={port} profile=private,public enable=yes";
        var cmd = string.Join(" & ",
            $"netsh advfirewall firewall delete rule name=\"{RuleName}\"",
            "netsh advfirewall firewall delete rule name=\"voltageserver.exe\"",
            add);
        try
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {cmd}")
            {
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            p?.WaitForExit(15000);
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // the user clicked "No" on the admin prompt
        }
    }
}
