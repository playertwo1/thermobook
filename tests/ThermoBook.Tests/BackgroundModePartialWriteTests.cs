using ThermoBook.Services;

namespace ThermoBook.Tests;

public class BackgroundModePartialWriteTests
{
    private static readonly Guid Plan = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Falha_em_DC_no_mesmo_item_restaura_AC_ou_preserva_o_backup(bool falhaNaRestauracao)
    {
        var lid = PowerService.LidAction;
        var standby = PowerService.StandbyIdle;
        var hibernate = PowerService.HibernateIdle;
        var valores = new Dictionary<Guid, (uint Ac, uint Dc)>
        {
            [lid] = (1, 2),
            [standby] = (900, 300),
            [hibernate] = (3600, 1800),
        };
        var salvos = new List<Settings>();
        var erroDc = new InvalidOperationException("falha na escrita em bateria");
        int commits = 0;

        (uint Ac, uint Dc)? Read(Guid plan, Guid sub, Guid setting) => valores[setting];

        bool Write(Guid plan, Guid sub, Guid setting, uint ac, uint dc)
        {
            valores[setting] = (ac, dc);
            return true;
        }

        bool PartialWrite(Guid plan, Guid sub, Guid setting, uint ac, uint dc)
        {
            if (setting == standby && ac == 0 && dc == 0)
            {
                valores[setting] = (ac, valores[setting].Dc);
                throw erroDc;
            }

            if (setting == standby && falhaNaRestauracao)
                throw new InvalidOperationException("falha na restauração");

            return Write(plan, sub, setting, ac, dc);
        }

        var erro = Assert.Throws<InvalidOperationException>(() =>
            BackgroundMode.Enable(new Settings(), Plan, Read, PartialWrite, salvos.Add, commit: () => commits++));

        Assert.Same(erroDc, erro);
        Assert.Equal(0, commits);
        Assert.Equal((1u, 2u), valores[lid]);
        Assert.Equal((3600u, 1800u), valores[hibernate]);
        if (falhaNaRestauracao)
        {
            Assert.Equal((0u, 300u), valores[standby]);
            var backup = Assert.Single(salvos);
            Assert.Equal(new PairValue(900, 300), backup.BackgroundPlans![Plan.ToString()]["standby"]);

            var desligado = BackgroundMode.Disable(backup, Write, salvos.Add);
            Assert.False(BackgroundMode.IsOn(desligado));
        }
        else
        {
            Assert.Equal(2, salvos.Count);
            Assert.True(BackgroundMode.IsOn(salvos[0]));
            Assert.False(BackgroundMode.IsOn(salvos[1]));
        }

        Assert.Equal((900u, 300u), valores[standby]);
    }

    [Fact]
    public void Plano_novo_nao_grava_configuracao_sem_backup()
    {
        var gravados = new List<Guid>();
        var standby = PowerService.StandbyIdle;

        (uint Ac, uint Dc)? Read(Guid plan, Guid sub, Guid setting) =>
            setting == standby ? (900u, 300u) : null;

        bool Write(Guid plan, Guid sub, Guid setting, uint ac, uint dc)
        {
            gravados.Add(setting);
            return true;
        }

        BackgroundMode.Enable(new Settings(), Plan, Read, Write, _ => { });

        Assert.Equal(standby, Assert.Single(gravados));
    }
}
