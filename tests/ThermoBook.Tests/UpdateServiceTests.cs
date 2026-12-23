using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ThermoBook.Services;

namespace ThermoBook.Tests;

public class UpdateServiceTests
{
    private const string Dl = "https://github.com/playertwo1/thermobook/releases/download/";
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789ABCDEF";

    private static string Rel(string tag, bool pre = false, bool draft = false, string? asset = "default", string digest = "sha256:" + Hash)
    {
        string name = asset == "default" ? $"ThermoBook-Setup-{tag.TrimStart('v')}.exe" : asset ?? "";
        string assets = asset is null ? "[]" :
            $$"""[{ "name": "{{name}}", "browser_download_url": "{{Dl}}{{tag}}/{{name}}", "size": 141000000, "digest": "{{digest}}" }]""";
        return $$"""{ "tag_name": "{{tag}}", "prerelease": {{pre.ToString().ToLower()}}, "draft": {{draft.ToString().ToLower()}}, "html_url": "https://github.com/playertwo1/thermobook/releases/tag/{{tag}}", "assets": {{assets}} }""";
    }

    private static string List(params string[] releases) => "[" + string.Join(",", releases) + "]";

    private static AppVersion V(string s) => AppVersion.Parse(s)!;

    [Theory]
    [InlineData("0.2.0-beta.1", "0.2.0")]
    [InlineData("0.2.0", "0.2.1")]
    [InlineData("0.2.1", "0.3.0")]
    [InlineData("0.9.0", "0.10.0")]       // numérico, não por texto
    [InlineData("0.3.0", "1.0.0")]
    [InlineData("0.2.0-beta.1", "0.2.0-beta.2")]
    [InlineData("0.2.0-beta.2", "0.2.0-beta.10")]
    [InlineData("0.2.0-alpha", "0.2.0-beta")]
    [InlineData("0.2.0-1", "0.2.0-alpha")] // número < texto (SemVer)
    [InlineData("0.2.0-beta", "0.2.0-beta.1")]
    public void Ordem_das_versoes(string menor, string maior)
    {
        Assert.True(V(menor) < V(maior));
        Assert.True(V(maior) > V(menor));
    }

    [Fact]
    public void Versao_aceita_v_e_o_commit_do_dotnet_e_recusa_lixo()
    {
        Assert.Equal(V("0.1.0"), V("v0.1.0"));
        Assert.Equal(V("0.1.0"), V("0.1.0+dd4974863a6043177b7a4c55f5dc3a2451e0b771"));
        Assert.Equal("0.2.0-beta.1", V("v0.2.0-beta.1").ToString());
        foreach (var ruim in new[] { "", "abc", "1.2", "1.2.3.4", "v", "latest", "1.2.x" }) Assert.Null(AppVersion.Parse(ruim));
        Assert.Null(AppVersion.Parse(null));
    }

    [Fact]
    public void Acha_a_mais_nova_com_instalador_e_o_digest_em_minusculo()
    {
        var info = UpdateService.Pick(List(Rel("v0.2.1"), Rel("v0.3.0"), Rel("v0.2.0")), V("0.2.0"), includeBeta: false)!;
        Assert.Equal("v0.3.0", info.Tag);
        Assert.Equal(V("0.3.0"), info.Version);
        Assert.Equal("ThermoBook-Setup-0.3.0.exe", info.FileName);
        Assert.Equal(Dl + "v0.3.0/ThermoBook-Setup-0.3.0.exe", info.DownloadUrl);
        Assert.Equal(141000000, info.Size);
        Assert.Equal(Hash.ToLowerInvariant(), info.Sha256);
        Assert.EndsWith("/tag/v0.3.0", info.PageUrl);
    }

    [Fact]
    public void Sem_versao_mais_nova_nao_ha_atualizacao()
    {
        Assert.Null(UpdateService.Pick(List(Rel("v0.2.0"), Rel("v0.1.0")), V("0.2.0"), false)); // igual não conta
        Assert.Null(UpdateService.Pick("[]", V("0.2.0"), false));
    }

    [Fact]
    public void Pre_lancamento_so_com_a_opcao_ligada()
    {
        string json = List(Rel("v0.3.0-beta.1", pre: true), Rel("v0.2.0"));
        Assert.Null(UpdateService.Pick(json, V("0.2.0"), includeBeta: false));
        Assert.Equal("v0.3.0-beta.1", UpdateService.Pick(json, V("0.2.0"), includeBeta: true)!.Tag);
    }

    [Fact]
    public void Beta_nao_oferece_a_beta_anterior_e_a_final_vence_a_beta_da_mesma_versao()
    {
        Assert.Equal("v0.2.0", UpdateService.Pick(List(Rel("v0.2.0"), Rel("v0.2.0-beta.2", pre: true)), V("0.2.0-beta.1"), true)!.Tag);
        Assert.Null(UpdateService.Pick(List(Rel("v0.2.0-beta.1", pre: true)), V("0.2.0-beta.1"), true));
    }

    [Fact]
    public void Tag_com_hifen_sem_flag_de_pre_lancamento_tambem_conta_como_beta()
    {
        Assert.Null(UpdateService.Pick(List(Rel("v0.3.0-rc.1", pre: false)), V("0.2.0"), includeBeta: false));
    }

    [Fact]
    public void Rascunho_e_release_sem_instalador_ou_com_instalador_estranho_sao_ignorados()
    {
        Assert.Null(UpdateService.Pick(List(Rel("v0.3.0", draft: true)), V("0.2.0"), true));
        Assert.Null(UpdateService.Pick(List(Rel("v0.3.0", asset: null)), V("0.2.0"), true));
        Assert.Null(UpdateService.Pick(List(Rel("v0.3.0", asset: "ThermoBook-source.zip")), V("0.2.0"), true));
        Assert.Null(UpdateService.Pick(List(Rel("v0.3.0", asset: "evil.exe")), V("0.2.0"), true));
        // a mais nova não tem instalador: oferece a anterior que tem
        Assert.Equal("v0.2.5", UpdateService.Pick(List(Rel("v0.3.0", asset: null), Rel("v0.2.5")), V("0.2.0"), false)!.Tag);
    }

    [Theory]
    [InlineData("http://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe")]  // sem HTTPS
    [InlineData("https://evil.example/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe")]
    [InlineData("https://github.com/outro/repo/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe")]
    [InlineData("https://github.com/playertwo1/thermobook-evil/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe")]
    public void Download_so_do_proprio_repositorio_por_https(string url)
    {
        string json = $$"""[{ "tag_name": "v0.3.0", "prerelease": false, "draft": false, "html_url": "x", "assets": [{ "name": "ThermoBook-Setup-0.3.0.exe", "browser_download_url": "{{url}}", "size": 1 }] }]""";
        Assert.Null(UpdateService.Pick(json, V("0.2.0"), true));
    }

    [Theory]
    [InlineData("")]
    [InlineData("md5:abc")]
    [InlineData("sha256:curto")]
    [InlineData("sha256:zzzz456789abcdef0123456789abcdef0123456789abcdef0123456789ABCDEF")]
    public void Digest_ausente_ou_invalido_vira_null_mas_a_release_continua(string digest)
    {
        var info = UpdateService.Pick(List(Rel("v0.3.0", digest: digest)), V("0.2.0"), false)!;
        Assert.Null(info.Sha256);
    }

    [Theory]
    [InlineData("{ \"message\": \"Not Found\" }")] // objeto no lugar de lista
    [InlineData("[1, \"x\", null, {}]")]
    [InlineData("[{ \"tag_name\": 5 }]")]
    [InlineData("[{ \"tag_name\": \"v9.0.0\", \"assets\": \"x\" }]")]
    public void Resposta_estranha_nao_lanca_e_nao_oferece_nada(string json) => Assert.Null(UpdateService.Pick(json, V("0.2.0"), true));

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(reply(request));
        }
    }

    [Fact]
    public async Task Consulta_a_API_com_user_agent_generico_e_devolve_a_atualizacao()
    {
        var fake = new Fake(_ => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(List(Rel("v0.3.0"))) });
        var result = await UpdateService.CheckAsync("0.2.0+abc123", false, fake);
        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.Equal("v0.3.0", result.Info!.Tag);
        Assert.Null(result.Error);
        var req = Assert.Single(fake.Requests);
        Assert.Equal(UpdateService.ReleasesUrl, req.RequestUri!.ToString());
        Assert.Equal("ThermoBook/1", req.Headers.UserAgent.ToString()); // nada do usuário, da máquina ou da versão instalada
        Assert.Null(req.Headers.Authorization);
    }

    [Fact]
    public async Task Sem_versao_nova_na_API_devolve_UpToDate()
    {
        var fake = new Fake(_ => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(List(Rel("v0.2.0"))) });
        var result = await UpdateService.CheckAsync("0.2.0", false, fake);
        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.Null(result.Info);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.Forbidden, "Limite de consultas")]  // limite de consultas (403)
    [InlineData(System.Net.HttpStatusCode.NotFound, "404")]
    [InlineData(System.Net.HttpStatusCode.InternalServerError, "500")]
    public async Task Erro_da_API_devolve_Failed_com_motivo_em_PT_BR(System.Net.HttpStatusCode status, string esperado)
    {
        var result = await UpdateService.CheckAsync("0.2.0", true, new Fake(_ => new(status)));
        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Null(result.Info);
        Assert.Contains(esperado, result.Error);
    }

    [Fact]
    public async Task Sem_rede_timeout_ou_json_quebrado_devolvem_Failed_em_PT_BR()
    {
        var semRede = await UpdateService.CheckAsync("0.2.0", true, new Fake(_ => throw new HttpRequestException("sem rede")));
        Assert.Equal(UpdateCheckStatus.Failed, semRede.Status);
        Assert.Contains("conexão", semRede.Error!, StringComparison.OrdinalIgnoreCase);

        var timeout = await UpdateService.CheckAsync("0.2.0", true, new Fake(_ => throw new TaskCanceledException("timeout")));
        Assert.Equal(UpdateCheckStatus.Failed, timeout.Status);
        Assert.Contains("Tempo esgotado", timeout.Error!, StringComparison.OrdinalIgnoreCase);

        var jsonRuim = await UpdateService.CheckAsync("0.2.0", true, new Fake(_ => new(System.Net.HttpStatusCode.OK) { Content = new StringContent("{ nao e json") }));
        Assert.Equal(UpdateCheckStatus.Failed, jsonRuim.Status);
        Assert.Contains("inválida", jsonRuim.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Versao_atual_ilegivel_nem_chama_a_rede()
    {
        var fake = new Fake(_ => new(System.Net.HttpStatusCode.OK));
        var result = await UpdateService.CheckAsync("dev", true, fake);
        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public void Verifica_ao_abrir_e_depois_uma_vez_por_dia()
    {
        var agora = new DateTime(2026, 11, 18, 12, 0, 0);
        Assert.True(UpdateService.Due(null, agora));
        Assert.False(UpdateService.Due(agora.AddHours(-23), agora));
        Assert.True(UpdateService.Due(agora.AddHours(-24), agora));
        Assert.True(UpdateService.Due(agora.AddHours(2), agora)); // relógio voltou: não fica sem verificar
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource RequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task CheckAsync_cancelado_aborta_prontamente_sem_aplicar_resultado_na_UI()
    {
        using var cts = new CancellationTokenSource();
        var handler = new BlockingHandler();
        bool uiUpdated = false;

        async Task RunCheck()
        {
            var result = await UpdateService.CheckAsync("0.2.0", includeBeta: false, handler: handler, cancel: cts.Token);
            if (!cts.IsCancellationRequested)
                uiUpdated = result.Status == UpdateCheckStatus.Available;
        }

        var checkTask = RunCheck();

        await handler.RequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checkTask.WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.False(uiUpdated);
    }

    [Theory]
    [InlineData("https://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", true)]
    [InlineData("http://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", false)]
    [InlineData("HTTPS://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", false)]
    [InlineData("https://github.com/playertwo1/thermobook-evil/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe", false)]
    [InlineData("https://evil.example/ThermoBook-Setup-0.3.0.exe", false)]
    [InlineData("", false)]
    public void IsTrustedDownloadUrl_valida_prefixo_ordinal_do_repositorio(string url, bool esperado)
    {
        Assert.Equal(esperado, UpdateService.IsTrustedDownloadUrl(url));
    }

    private sealed class TrackedHandler : HttpMessageHandler
    {
        public bool Disposed { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void ResolveHttpClient_reaproveita_compartilhado_ou_cria_cliente_proprio_sem_descartar_handler()
    {
        var (sharedClient, sharedOwned) = UpdateService.ResolveHttpClient(UpdateService.SharedHttp, handler: null);
        Assert.Same(UpdateService.SharedHttp, sharedClient);
        Assert.Null(sharedOwned);

        using var handler = new TrackedHandler();
        var (clientWithAccept, ownedWithAccept) = UpdateService.ResolveHttpClient(UpdateService.SharedHttp, handler);
        Assert.Same(clientWithAccept, ownedWithAccept);
        Assert.NotSame(UpdateService.SharedHttp, clientWithAccept);
        Assert.Equal(TimeSpan.FromSeconds(10), clientWithAccept.Timeout);
        Assert.Contains(clientWithAccept.DefaultRequestHeaders.UserAgent, ua => ua.Product is { Name: "ThermoBook", Version: "1" });
        Assert.Contains(clientWithAccept.DefaultRequestHeaders.Accept, a => a.MediaType == "application/vnd.github+json");
        ownedWithAccept!.Dispose();
        Assert.False(handler.Disposed);

        var (clientNoAccept, ownedNoAccept) = UpdateService.ResolveHttpClient(UpdateInstaller.SharedHttp, handler);
        Assert.Same(clientNoAccept, ownedNoAccept);
        Assert.NotSame(UpdateInstaller.SharedHttp, clientNoAccept);
        Assert.Equal(TimeSpan.FromMinutes(10), clientNoAccept.Timeout);
        Assert.Contains(clientNoAccept.DefaultRequestHeaders.UserAgent, ua => ua.Product is { Name: "ThermoBook", Version: "1" });
        Assert.Empty(clientNoAccept.DefaultRequestHeaders.Accept);
        ownedNoAccept!.Dispose();
        Assert.False(handler.Disposed);
    }
}

public class UpdateInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thermobook-tests", "upd-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static readonly byte[] Bytes = System.Text.Encoding.ASCII.GetBytes(new string('x', 200_000) + "instalador");
    private static readonly string Sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Bytes));
    private const string Url = "https://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe";

    private static UpdateInfo Info(string? sha = "ok", long? size = null, string url = Url, string file = "ThermoBook-Setup-0.3.0.exe") =>
        new(AppVersion.Parse("0.3.0")!, "v0.3.0", url, file, size ?? Bytes.Length, sha == "ok" ? Sha : sha, "https://github.com/playertwo1/thermobook/releases/tag/v0.3.0");

    private sealed class Fake(Func<HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(reply());
        }
    }

    private static Fake Serve(byte[]? body = null, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK) =>
        new(() => new(status) { Content = new ByteArrayContent(body ?? Bytes) });

    [Fact]
    public async Task Baixa_confere_o_hash_e_guarda_o_instalador()
    {
        var progresso = new List<int>();
        var r = await UpdateInstaller.DownloadAsync(Info(), _dir, new Progress<int>(progresso.Add), Serve());
        Assert.Null(r.Error);
        Assert.Equal(Path.Combine(_dir, "ThermoBook-Setup-0.3.0.exe"), r.Path);
        Assert.Equal(Bytes, File.ReadAllBytes(r.Path!));
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
    }

    [Fact]
    public async Task Hash_diferente_apaga_tudo_e_nao_entrega_caminho()
    {
        var r = await UpdateInstaller.DownloadAsync(Info(sha: new string('0', 64)), _dir, null, Serve());
        Assert.Null(r.Path);
        Assert.Contains("SHA-256", r.Error);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Sem_hash_na_Release_nem_baixa()
    {
        var fake = Serve();
        var r = await UpdateInstaller.DownloadAsync(Info(sha: null), _dir, null, fake);
        Assert.Null(r.Path);
        Assert.Equal(0, fake.Calls);
        Assert.False(Directory.Exists(_dir));
    }

    [Theory]
    [InlineData("http://github.com/playertwo1/thermobook/releases/download/v0.3.0/ThermoBook-Setup-0.3.0.exe")]
    [InlineData("https://evil.example/ThermoBook-Setup-0.3.0.exe")]
    public async Task Endereco_fora_do_repositorio_nao_baixa(string url)
    {
        var fake = Serve();
        Assert.Null((await UpdateInstaller.DownloadAsync(Info(url: url), _dir, null, fake)).Path);
        Assert.Equal(0, fake.Calls);
    }

    [Theory]
    [InlineData(@"..\ThermoBook-Setup-0.3.0.exe")]
    [InlineData(@"sub\ThermoBook-Setup-0.3.0.exe")]
    [InlineData("")]
    public async Task Nome_com_caminho_nao_baixa(string file)
    {
        var fake = Serve();
        Assert.Null((await UpdateInstaller.DownloadAsync(Info(file: file), _dir, null, fake)).Path);
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task Tamanho_diferente_do_da_Release_e_recusado()
    {
        Assert.Null((await UpdateInstaller.DownloadAsync(Info(size: Bytes.Length + 1), _dir, null, Serve())).Path);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Erro_de_HTTP_ou_de_rede_vira_mensagem_sem_excecao()
    {
        var r = await UpdateInstaller.DownloadAsync(Info(), _dir, null, Serve(status: System.Net.HttpStatusCode.NotFound));
        Assert.Contains("404", r.Error);
        var r2 = await UpdateInstaller.DownloadAsync(Info(), _dir, null, new Fake(() => throw new HttpRequestException("sem rede")));
        Assert.Contains("sem rede", r2.Error);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Instalador_roda_silencioso_sem_UAC_e_fechando_o_app()
    {
        System.Diagnostics.ProcessStartInfo? visto = null;
        Assert.True(UpdateInstaller.Start(@"C:\Temp\x.exe", psi => { visto = psi; return System.Diagnostics.Process.GetCurrentProcess(); }));
        Assert.Equal(["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS"], visto!.ArgumentList);
        Assert.NotEqual("runas", visto.Verb);
        Assert.False(UpdateInstaller.Start(@"C:\Temp\x.exe", _ => throw new System.ComponentModel.Win32Exception(2)));
    }

    private sealed class TrackedProcess : System.Diagnostics.Process
    {
        public bool IsDisposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class ChunkedContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            stream.WriteAsync(data, 0, data.Length);
        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    [Fact]
    public async Task Stream_acima_do_limite_fecha_arquivo_e_nao_deixa_part_orfao()
    {
        byte[] excesso = new byte[4096];
        Array.Fill(excesso, (byte)'a');
        var fake = new Fake(() => new(System.Net.HttpStatusCode.OK) { Content = new ChunkedContent(excesso) });

        var r = await UpdateInstaller.DownloadAsync(Info(size: 0), _dir, null, fake, maxBytes: 1024);

        Assert.Null(r.Path);
        Assert.Contains("maior do que o esperado", r.Error);
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Start_descarta_o_handle_do_Process_apos_iniciar()
    {
        var proc = new TrackedProcess();
        Assert.True(UpdateInstaller.Start(@"C:\Temp\x.exe", _ => proc));
        Assert.True(proc.IsDisposed);

        Assert.False(UpdateInstaller.Start(@"C:\Temp\x.exe", _ => null));
    }

    [Fact]
    public void HttpClient_compartilhado_reaproveita_instancia_e_mantem_cabecalhos()
    {
        Assert.Same(UpdateInstaller.SharedHttp, UpdateInstaller.SharedHttp);
        Assert.Equal(TimeSpan.FromMinutes(10), UpdateInstaller.SharedHttp.Timeout);
        Assert.Contains(UpdateInstaller.SharedHttp.DefaultRequestHeaders.UserAgent,
            ua => ua.Product is { Name: "ThermoBook", Version: "1" });

        Assert.Same(UpdateService.SharedHttp, UpdateService.SharedHttp);
        Assert.Equal(TimeSpan.FromSeconds(10), UpdateService.SharedHttp.Timeout);
        Assert.Contains(UpdateService.SharedHttp.DefaultRequestHeaders.UserAgent,
            ua => ua.Product is { Name: "ThermoBook", Version: "1" });
        Assert.Contains(UpdateService.SharedHttp.DefaultRequestHeaders.Accept,
            a => a.MediaType == "application/vnd.github+json");
    }

    [Fact]
    public void Release_com_nome_de_instalador_com_caminho_e_ignorada()
    {
        string json = """[{ "tag_name": "v0.3.0", "assets": [{ "name": "ThermoBook-Setup-..\\x.exe", "browser_download_url": "https://github.com/playertwo1/thermobook/releases/download/v0.3.0/a.exe", "size": 1 }] }]""";
        Assert.Null(UpdateService.Pick(json, AppVersion.Parse("0.2.0")!, true));
    }

    [Fact]
    public void Configuracoes_de_atualizacao_vem_ligadas_para_avisar_e_beta_desligado()
    {
        var s = new Settings();
        Assert.True(s.CheckUpdates);
        Assert.False(s.UpdateBeta);
        Assert.Null(s.LastUpdateCheck);
        var path = Path.Combine(Path.GetTempPath(), "thermobook-tests", Guid.NewGuid() + ".json");
        var store = new SettingsStore(path);
        var quando = new DateTime(2026, 11, 18, 9, 30, 0);
        store.Save(new Settings(CheckUpdates: false, UpdateBeta: true, LastUpdateCheck: quando, NotifiedVersion: "v0.3.0"));
        var lido = store.Load();
        Assert.Equal((false, true, quando, "v0.3.0"), (lido.CheckUpdates, lido.UpdateBeta, lido.LastUpdateCheck, lido.NotifiedVersion));
    }

    [Fact]
    public void Aba_Configuracoes_mostra_a_versao_e_cada_caixa_muda_so_o_seu_campo()
    {
        List<Settings> salvas = [];
        var atual = new Settings();
        SettingsPage? pagina = null;
        int cliquesInstalar = 0, cliquesVerificar = 0;
        pagina = new SettingsPage(
            edit => { atual = edit(atual); salvas.Add(atual); pagina!.Show(atual, false); return null; },
            _ => { },
            installUpdate: () => cliquesInstalar++,
            checkUpdate: () => cliquesVerificar++);
        using (pagina)
        {
            pagina.Show(atual, false); // como o TrayApp: mostra o que está salvo antes de o usuário mexer
            Assert.True(pagina.CheckUpdates.Checked);
            Assert.Equal("Ainda não verificado.", pagina.UpdateStatus.Text);
            Assert.True(pagina.CheckNow.Enabled);
            Assert.False(pagina.UpdateNow.Visible);
            Assert.False(pagina.UpdateProgress.Visible);

            pagina.CheckNow.PerformClick();
            Assert.Equal(1, cliquesVerificar);

            var info = new UpdateInfo(AppVersion.Parse("0.3.0")!, "v0.3.0", Url, "ThermoBook-Setup-0.3.0.exe", 1, Sha, "x");
            pagina.ShowUpdate(UpdateUiState.Available(info));
            Assert.Equal("Versão 0.3.0 disponível.", pagina.UpdateStatus.Text);
            Assert.Equal(Theme.Accent, pagina.UpdateStatus.ForeColor);
            Assert.True(pagina.UpdateNow.Visible);
            Assert.True(pagina.UpdateNow.Enabled);
            pagina.UpdateNow.PerformClick();
            Assert.Equal(1, cliquesInstalar);

            pagina.CheckUpdates.Checked = false;
            pagina.UpdateBeta.Checked = true;
            Assert.Equal(new Settings(CheckUpdates: false, UpdateBeta: true), salvas[^1]);
        }
    }

    [Fact]
    public void SettingsPage_ShowUpdate_renderiza_todos_os_estados_inline()
    {
        using var pagina = new SettingsPage(_ => null, _ => { });
        var info = new UpdateInfo(AppVersion.Parse("0.3.0")!, "v0.3.0", Url, "ThermoBook-Setup-0.3.0.exe", 1024, Sha, "x");

        pagina.ShowUpdate(UpdateUiState.Disabled());
        Assert.Equal("Verificação automática desativada.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Muted, pagina.UpdateStatus.ForeColor);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.Equal("Verificar agora", pagina.CheckNow.Text);
        Assert.False(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateProgress.Visible);

        pagina.ShowUpdate(UpdateUiState.Idle());
        Assert.Equal("Ainda não verificado.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Muted, pagina.UpdateStatus.ForeColor);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);

        pagina.ShowUpdate(UpdateUiState.Checking());
        Assert.Equal("Verificando atualizações...", pagina.UpdateStatus.Text);
        Assert.False(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateProgress.Visible);

        var quando = DateTime.Today.AddHours(14).AddMinutes(30);
        pagina.ShowUpdate(UpdateUiState.UpToDate(quando, "0.2.0+abc123"));
        Assert.Contains("0.2.0", pagina.UpdateStatus.Text);
        Assert.Contains("14:30", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Muted, pagina.UpdateStatus.ForeColor);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);

        pagina.ShowUpdate(UpdateUiState.CheckFailed("Sem conexão com a internet."));
        Assert.Equal("Sem conexão com a internet.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.UpdateStatus.ForeColor);
        Assert.Equal("Tentar novamente", pagina.CheckNow.Text);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.False(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);

        pagina.ShowUpdate(UpdateUiState.CheckFailed("Sem conexão com a internet.", info));
        Assert.Equal("Sem conexão com a internet.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.UpdateStatus.ForeColor);
        Assert.Equal("Tentar novamente", pagina.CheckNow.Text);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.Equal("Atualizar agora", pagina.UpdateNow.Text);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.True(pagina.UpdateNow.Enabled);

        pagina.ShowUpdate(UpdateUiState.CheckFailed("Sem conexão com a internet.", info), installing: true);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);
        Assert.False(pagina.CheckNow.Enabled);

        pagina.ShowUpdate(UpdateUiState.Downloading(info, 64));
        Assert.Equal("Versão 0.3.0 disponível · Baixando atualização... 64%", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.Accent, pagina.UpdateStatus.ForeColor);
        Assert.True(pagina.UpdateProgress.Visible);
        Assert.Equal(64, pagina.UpdateProgress.Percent);
        Assert.Equal("64%", pagina.UpdateProgress.AccessibilityObject.Value);
        Assert.Equal(3, pagina.UpdateProgress.Height);
        Assert.False(pagina.CheckNow.Enabled);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.False(pagina.UpdateNow.Enabled);
        Assert.Equal("Baixando 64%...", pagina.UpdateNow.Text);

        pagina.ShowUpdate(UpdateUiState.InstallFailed(info, "SHA-256 inválido."));
        Assert.Equal("SHA-256 inválido.", pagina.UpdateStatus.Text);
        Assert.Equal(Theme.TempHot, pagina.UpdateStatus.ForeColor);
        Assert.False(pagina.UpdateProgress.Visible);
        Assert.True(pagina.CheckNow.Enabled);
        Assert.True(pagina.UpdateNow.Visible);
        Assert.True(pagina.UpdateNow.Enabled);
        Assert.Equal("Atualizar agora", pagina.UpdateNow.Text);
    }

    [Fact]
    public void UpdateProgressBar_expoe_porcentagem_e_notifica_acessibilidade()
    {
        using var bar = new SettingsPage.UpdateProgressBar
        {
            Width = 420,
            Height = 3,
            AccessibleName = "Progresso do download da atualização",
        };
        _ = bar.Handle;

        Assert.Equal(AccessibleRole.ProgressBar, bar.AccessibilityObject.Role);
        Assert.Equal("Progresso do download da atualização", bar.AccessibilityObject.Name);
        Assert.Equal("0%", bar.AccessibilityObject.Value);

        bar.Percent = 42;
        Assert.Equal(42, bar.Percent);
        Assert.Equal("42%", bar.AccessibilityObject.Value);

        bar.Percent = 150;
        Assert.Equal(100, bar.Percent);
        Assert.Equal("100%", bar.AccessibilityObject.Value);

        bar.Percent = -10;
        Assert.Equal(0, bar.Percent);
        Assert.Equal("0%", bar.AccessibilityObject.Value);
    }

    private sealed class CancellableDownloadHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task DownloadAsync_cancelado_aborta_limpa_parcial_e_nao_inicia_instalador()
    {
        using var cts = new CancellationTokenSource();
        var handler = new CancellableDownloadHandler();
        bool installerStarted = false;
        bool uiTouchedAfterCancel = false;

        async Task<DownloadResult> RunDownload()
        {
            var r = await UpdateInstaller.DownloadAsync(Info(), _dir, progress: null, handler: handler, cancel: cts.Token);
            if (cts.IsCancellationRequested)
                return r;
            if (r.Path is not null) installerStarted = true;
            uiTouchedAfterCancel = true;
            return r;
        }

        var downloadTask = RunDownload();

        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        var result = await downloadTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(result.Path);
        Assert.False(installerStarted);
        Assert.False(uiTouchedAfterCancel);
        Assert.False(Directory.Exists(_dir) && Directory.GetFiles(_dir, "*.part").Length > 0);
    }
}
