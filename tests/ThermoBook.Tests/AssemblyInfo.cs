// Os testes WinForms compartilham o foco de janela do processo no Windows;
// desabilitar o paralelismo entre coleções evita disputas de ativação/desativação no CI.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
