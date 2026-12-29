using System.Diagnostics;
using MgaAfterDrive.Native;

namespace MgaAfterDrive.IO;

/// <summary>
/// 登録アプリの起動（シェル実行）。起動先は通常権限で動かす。
/// </summary>
public static class ProcessLaunch
{
    public static bool TryStart(string filePath, string? arguments, out string error)
    {
        error = string.Empty;
        var trimmed = filePath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            error = "パスが空です。";
            return false;
        }

        if (!File.Exists(trimmed))
        {
            error = $"ファイルが見つかりません: {trimmed}";
            return false;
        }

        try
        {
            StartAsUser(
                trimmed,
                arguments ?? string.Empty,
                Path.GetDirectoryName(trimmed) ?? Environment.CurrentDirectory);
            return true;
        }
        catch (Exception ex) when (
            ex is InvalidOperationException
                or System.ComponentModel.Win32Exception
                or IOException
                or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 本アプリが昇格中ならエクスプローラー経由で起動し、管理者権限を引き継がせない。
    /// </summary>
    internal static void StartAsUser(string file, string arguments, string workingDirectory)
    {
        if (Environment.IsPrivilegedProcess)
        {
            DesktopShellExecute.Execute(file, arguments, workingDirectory);
            return;
        }

        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = file,
            Arguments = arguments,
            UseShellExecute = true,
            WorkingDirectory = workingDirectory,
        });
    }
}
