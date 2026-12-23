using System.Management;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public sealed class RefactorRegressionTests
{
    [Fact]
    public void WmiSession_desabilitada_retorna_vazio_em_Query_e_null_em_First_sem_erro()
    {
        var session = new SensorService.WmiSession("CPU");
        session.RecordManagementError(ManagementStatus.InvalidClass);

        Assert.True(session.IsDisabled);
        Assert.Empty(session.Query("SELECT * FROM Win32_Processor", _ => 1));
        Assert.Null(session.First("SELECT * FROM Win32_Processor", _ => 42));
        Assert.Null(session.LastError);
    }

    [Fact]
    public void WmiSession_RecordManagementError_permanente_desabilita_e_limpa_erro()
    {
        var session = new SensorService.WmiSession("temperatura");
        session.RecordManagementError(ManagementStatus.InvalidClass);

        Assert.True(session.IsDisabled);
        Assert.Null(session.LastError);

        session.Reset();
        Assert.True(session.IsDisabled);
    }

    [Fact]
    public void UpdateService_Pick_ignora_SHA256SUMS_listado_antes_do_instalador()
    {
        const string digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string json = $$"""
        [
          {
            "tag_name": "v2.0.0",
            "draft": false,
            "prerelease": false,
            "html_url": "https://github.com/playertwo1/thermobook/releases/tag/v2.0.0",
            "assets": [
              {
                "name": "SHA256SUMS.txt",
                "browser_download_url": "https://github.com/playertwo1/thermobook/releases/download/v2.0.0/SHA256SUMS.txt",
                "size": 128
              },
              {
                "name": "ThermoBook-Setup-2.0.0.exe",
                "browser_download_url": "https://github.com/playertwo1/thermobook/releases/download/v2.0.0/ThermoBook-Setup-2.0.0.exe",
                "size": 5242880,
                "digest": "sha256:{{digest}}"
              }
            ]
          }
        ]
        """;

        var mine = AppVersion.Parse("1.0.0")!;
        var picked = UpdateService.Pick(json, mine, includeBeta: false);

        Assert.NotNull(picked);
        Assert.Equal("ThermoBook-Setup-2.0.0.exe", picked.FileName);
        Assert.Equal(digest, picked.Sha256);
    }
}
