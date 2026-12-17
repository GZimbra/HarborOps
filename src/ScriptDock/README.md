<div align="center">
  <img src="docs/img/banner.svg" width="100%" alt="ScriptDock: doca de scripts com agendamento" />

  <h1>《 ScriptDock — Doca de scripts agendados 》</h1>

  <p>App desktop Windows que cadastra scripts (.py, .ps1, .bat, .exe), executa sob demanda ou por agendamento, captura stdout/stderr/exit code/duração em SQLite e continua rodando na bandeja do sistema. Local, sem servidor.</p>

  <p>
    <img src="https://img.shields.io/badge/C%23-12-239120?style=flat-square&logo=csharp&logoColor=white" alt="C# 12" />
    <img src="https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 8" />
    <img src="https://img.shields.io/badge/WPF-MVVM-0078D4?style=flat-square&logo=windows&logoColor=white" alt="WPF MVVM" />
    <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=flat-square&logo=windows11&logoColor=white" alt="Windows 10 e 11" />
    <img src="https://img.shields.io/badge/SQLite-EF%20Core%208-003B57?style=flat-square&logo=sqlite&logoColor=white" alt="SQLite com EF Core 8" />
    <img src="https://img.shields.io/badge/Quartz.NET-3.22-555555?style=flat-square" alt="Quartz.NET 3.22" />
    <img src="https://img.shields.io/badge/testes-xUnit-5E1F87?style=flat-square" alt="Testes xUnit" />
  </p>
</div>

> [!WARNING]
> Os scripts rodam com os privilégios do usuário logado, sem sandbox. Cadastre apenas arquivos confiáveis: quem consegue gravar no `.py`/`.ps1` cadastrado consegue executar código na sua sessão no próximo disparo.

## Sumário

- [Sobre o Repositório](#sobre-o-repositório)
- [Módulos](#módulos)
- [Projeto](#projeto)
  - [Recursos](#recursos)
  - [Fluxo](#fluxo)
  - [Segurança](#segurança)
  - [Limitações conhecidas](#limitações-conhecidas)
- [Tecnologias](#tecnologias)
- [Como Rodar](#como-rodar)
- [Decisões e Desafios](#decisões-e-desafios)

## Sobre o Repositório

Tarefas operacionais manuais (exportações, limpezas, integrações, relatórios) costumam viver espalhadas em pastas e no Agendador de Tarefas do Windows, sem histórico legível. O ScriptDock concentra esses scripts num painel único: status de cada um, próxima execução, saída completa de cada rodada e ação de executar/pausar a um clique.

O código separa UI, motor de execução e persistência em projetos distintos. Core e Infrastructure são `net8.0` puros (testáveis em qualquer SO); só o App depende de Windows.

```text
ScriptDock.Core/            modelos, enums, contratos, parsing de argumentos, conversão de cron
ScriptDock.Infrastructure/  EF Core SQLite, ScriptRunnerService, Quartz (TriggerFactory, ScriptJob)
ScriptDock.App/             WPF MVVM: janelas, ViewModels, tema escuro, bandeja
ScriptDock.Tests/           xUnit: parser, cron, gatilhos, buffer e runner com processos reais
docs/schema.sql             DDL gerado da migration InitialCreate
samples/                    hello.py, hello.ps1, hello.bat para testar
```

## Módulos

| Módulo | Entrega | Descrição |
| --- | --- | --- |
| `ScriptDock.Core` | `net8.0` | `ScriptTask`, `ExecutionLog`, `IScriptRunner`, `ISchedulerService`, `CommandBuilder`, `CronConverter` |
| `ScriptDock.Infrastructure` | `net8.0` | `ScriptDockDbContext` + migrations, `ScriptTaskRepository`, `ScriptRunnerService`, `QuartzSchedulerService` |
| `ScriptDock.App` | `net8.0-windows` (WinExe) | `MainWindow`, `ScriptEditorWindow`, `LogViewerWindow`, `TrayIconService` |
| `ScriptDock.Tests` | `net8.0` | 55 testes; os de runner usam `/bin/sh` e são ignorados no Windows |

## Projeto

### Recursos

- **Cadastro:** nome, descrição, arquivo, argumentos, interpretador (Automático pela extensão, Python, Windows PowerShell, PowerShell 7, cmd, executável direto ou caminho personalizado), diretório de trabalho e tempo limite (padrão 60 min, 0 = sem limite).
- **Agendamento:** data/hora única, diário, semanal com dias escolhidos, a cada X minutos/horas ou cron. Cron aceita 5 campos Unix (`0 8 * * 1-5`) ou 6/7 campos Quartz. O editor mostra as 3 próximas execuções antes de salvar.
- **Pausar/ativar:** remove o gatilho sem excluir o script; execução manual continua disponível.
- **Execução:** assíncrona, fora da thread de UI. Uma execução por script por vez (manual e agendada não se sobrepõem). Até 8 execuções agendadas simultâneas no total.
- **Captura:** stdout e stderr separados, exit code, início, fim e duração. Saída limitada a 1.000.000 caracteres por stream: mantém o início e o fim, descarta o meio e marca o log como truncado.
- **Status na grade:** `Aguardando`, `Executando`, `Sucesso`, `Erro`, `Pausado`, mais cards de Total, Agendamentos ativos, Em execução e Com erro.
- **Logs:** histórico por script (últimas 200 execuções; as mais antigas são apagadas), saída completa por execução, visualização ao vivo da execução em andamento com auto-scroll, copiar e cancelar.
- **Bandeja:** fechar ou minimizar esconde a janela e mantém o agendador rodando; balão de notificação quando uma execução falha; opção de iniciar direto na bandeja (`--minimized`). Instância única por usuário.
- **Interface:** tema escuro próprio no estilo Windows 11 (paleta WinUI, Segoe Fluent Icons), barra de título escura via DWM.

### Fluxo

```mermaid
flowchart LR
    UI[MainWindow / ViewModels] -->|Executar agora| R[ScriptRunnerService]
    UI -->|salvar, pausar| S[QuartzSchedulerService]
    S -->|gatilho| Q[Quartz RAMJobStore]
    Q -->|ScriptJob| R
    R -->|Process + pipes async| P[python / powershell / cmd / exe]
    R -->|ExecutionLog| DB[(SQLite WAL)]
    S -->|NextRunAtUtc| DB
    R -->|eventos| UI
    DB --> UI
```

### Segurança

- Argumentos digitados são quebrados em tokens e passados via `ProcessStartInfo.ArgumentList`; nada é concatenado numa linha de shell.
- `cmd.exe` não segue as regras de aspas do MSVC. Para `.bat`/`.cmd`, argumentos com `& | < > ^ % ! " ( )` são recusados no editor e no runner (classe de falha conhecida como BatBadBut).
- PowerShell roda com `-NoProfile -NonInteractive -ExecutionPolicy Bypass -File`. O `Bypass` vale só para o processo filho; não altera a política da máquina.
- Sem elevação (`asInvoker`). O app não pede nem guarda credenciais.
- stdin do processo é fechado logo após o start: script que pede input recebe EOF em vez de travar.

### Limitações conhecidas

- Agendamentos só disparam com o ScriptDock aberto (janela ou bandeja). Para rodar sem sessão de usuário, use o Agendador de Tarefas do Windows ou um Windows Service.
- O Quartz usa armazenamento em memória; o banco é a fonte da verdade e tudo é reagendado na inicialização. Disparos perdidos com o app fechado não são recuperados; execução única com horário já passado fica sem agendamento.
- Intervalo conta a partir de quando o agendamento é criado ou o app inicia.
- O calendário do `DatePicker` usa o tema do sistema (claro).
- Python pelo nome `python` depende do PATH; o alias da Microsoft Store abre a loja em vez de executar. Informe o caminho do `python.exe` no cadastro se for o caso.

## Tecnologias

| Tecnologia | Uso |
| --- | --- |
| .NET 8 / C# 12 | runtime e linguagem |
| WPF | interface desktop |
| CommunityToolkit.Mvvm 8.4 | `ObservableObject`, `RelayCommand`, geradores de código |
| EF Core 8 + Microsoft.Data.Sqlite | persistência, migrations, `IDbContextFactory` |
| Quartz.NET 3.22 | gatilhos simples e cron, misfire, hosted service |
| Microsoft.Extensions.Hosting | DI, logging, ciclo de vida do Quartz |
| Hardcodet.NotifyIcon.Wpf 2.0 | ícone e menu na bandeja |
| xUnit | testes |

## Como Rodar

### Pré-requisitos

- Windows 10 1809+ ou Windows 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Opcional: Python 3 e PowerShell 7 no PATH, para os exemplos

### Passos

```powershell
git clone https://github.com/GZimbra/HarborOps.git
cd HarborOps\src\ScriptDock
dotnet run --project ScriptDock.App
```

Na primeira execução o banco é criado e migrado automaticamente. Clique em **Novo script**, aponte para `samples\hello.py` e use **Executar agora**.

Publicar um executável único:

```powershell
dotnet publish ScriptDock.App -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
.\publish\ScriptDock.exe
```

Iniciar com o Windows, já na bandeja: crie um atalho para `ScriptDock.exe --minimized` em `shell:startup`.

### Configuração

Tudo fica em `%LOCALAPPDATA%\ScriptDock`:

| Arquivo | Conteúdo |
| --- | --- |
| `scriptdock.db` | SQLite: tabelas `ScriptTasks` e `ExecutionLogs` (DDL em [docs/schema.sql](docs/schema.sql)) |
| `settings.json` | `MinimizeToTray` (padrão `true`), `StartMinimized` (`false`), `NotifyOnError` (`true`) |
| `scriptdock-errors.log` | avisos e erros do app (rotação em 5 MB) |

Limites do runner (saída por stream, logs retidos, espera de pipes) ficam em `RunnerOptions`, registrados em `ServiceCollectionExtensions`.

Nova migration após alterar o modelo:

```powershell
dotnet tool install --global dotnet-ef --version 8.0.*
cd ScriptDock.Infrastructure
dotnet ef migrations add NomeDaMudanca -o Data/Migrations
```

### Testes

```bash
dotnet test ScriptDock.Tests
```

Os testes de parser, cron, gatilhos e buffer rodam em qualquer SO. Os de `ScriptRunnerService` sobem processos reais via `/bin/sh` (captura, deadlock de pipes com 4 MB por stream, timeout matando netos, cancelamento, concorrência, retenção) e retornam sem verificar nada no Windows.

## Decisões e Desafios

<details>
<summary><b>stdout e stderr lidos em paralelo desde o start</b></summary>

Ler um pipe até o fim e só depois o outro trava o filho quando o segundo enche o buffer do SO (4 a 64 KB). O runner abre duas leituras assíncronas em blocos de 4 KB imediatamente após `Process.Start`. Teste: script que intercala 4 MB em cada stream termina sem travar.

</details>

<details>
<summary><b>Timeout mata a árvore inteira e não espera pipes para sempre</b></summary>

`Kill()` só no processo raiz deixa netos (ex.: `cmd` chamando `python`) vivos e segurando o pipe, e a leitura nunca recebe EOF. O runner usa `Kill(entireProcessTree: true)` e, depois que o processo sai, espera no máximo 5 s pelos pipes; se um neto desanexado ainda os mantiver abertos, a leitura é abandonada e o log registra o motivo.

</details>

<details>
<summary><b>IDbContextFactory em vez de DbContext injetado</b></summary>

UI, runner e jobs do Quartz acessam o banco em threads diferentes, e `DbContext` não é thread-safe. Cada operação cria um contexto curto. O SQLite roda em WAL para leitura da UI não bloquear a gravação do runner. Na inicialização, execuções que ficaram `Running` por queda do app viram `Cancelled`.

</details>

<details>
<summary><b>Buffer de saída com início e fim</b></summary>

Guardar tudo derruba o app com script que imprime gigabytes; cortar no limite perde o final, onde costuma estar o erro. O `BoundedTextBuffer` guarda metade do limite do início e um anel com a outra metade do fim.

</details>

<details>
<summary><b>Quartz em memória com SQLite como fonte da verdade</b></summary>

O JobStore ADO do Quartz exigiria um segundo schema e sincronia com o cadastro. Como o app só agenda enquanto está aberto, o estado do Quartz é descartável: ao iniciar, salvar ou pausar, o gatilho é recriado a partir do `ScriptTask`. Misfire configurado para não acumular disparos perdidos.

</details>

<details>
<summary><b>Tema escuro próprio em vez de biblioteca de UI</b></summary>

O tema Fluent nativo do WPF chegou só no .NET 9. Para .NET 8, um `ResourceDictionary` próprio (`Themes/Dark.xaml`) cobre os controles usados sem dependência extra; o custo é o calendário do `DatePicker` continuar claro.

</details>

---

<div align="center">
  <sub>Desenvolvido por <a href="https://github.com/GZimbra">GZimbra</a></sub>
</div>
