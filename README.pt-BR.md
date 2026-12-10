# Ultimate BackBinds

[English](README.md) · **Português (Brasil)**

Dá funções próprias aos **4 botões extras** do controle **8BitDo Ultimate 2 Wireless**
— **L4, R4, PL e PR** — como atalhos de teclado, teclas de mídia, texto, cliques de mouse
ou abrir programas e comandos — ou **remapeia para botões do próprio controle** (sozinhos ou em
combinação, ex.: R4 = L3 + R3), para jogos que não aceitam teclado. Funciona **sem Steam Input** e sem
driver. A experiência é inspirada nos *bindings* do Logitech G Hub.

> Projeto independente, sem afiliação com a 8BitDo. "8BitDo" e "Ultimate" são marcas dos seus donos.
> Licença [MIT](LICENSE) © 2026 dellasaviagio — avisos de terceiros em
> [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).

**Status:** v0.8.1. v0.1–v0.7 testadas pelo autor no hardware; Modo mouse (v0.8) em validação — veja
[Estado atual e próximos passos](#estado-atual-e-próximos-passos).

---

## Sumário

1. [Por que existe](#por-que-existe)
2. [O que faz](#o-que-faz)
3. [Requisitos de uso](#requisitos-de-uso)
4. [Como usar](#como-usar)
5. [Interface](#interface)
6. [Compilar, rodar e publicar](#compilar-rodar-e-publicar)
7. [Estrutura do repositório](#estrutura-do-repositório)
8. [Como funciona por dentro](#como-funciona-por-dentro)
9. [Protocolo do dongle](#protocolo-do-dongle)
10. [Modos do controle](#modos-do-controle)
11. [Decisões de design](#decisões-de-design)
12. [Limitações conhecidas](#limitações-conhecidas)
13. [Estado atual e próximos passos](#estado-atual-e-próximos-passos)

---

## Por que existe

O firmware do Ultimate 2 só deixa os botões extras **repetirem outros botões do controle**
(ou combinações deles). A tabela de mapeamento do firmware aceita apenas saídas de gamepad —
não existe tecla de teclado, mouse ou comando nessa estrutura. O Steam Input consegue atribuir
outras funções, mas só com o Steam aberto e configurado para isso.

O Ultimate BackBinds lê os 4 botões diretamente do dongle 2.4G e executa a ação escolhida no
Windows, em qualquer programa ou jogo.

## O que faz

- Ícone na bandeja do Windows; janela para configurar; opção de iniciar com o Windows.
- Para cada botão extra, uma ação:
  - **Atalho de teclado** — quaisquer teclas juntas (ex.: `Ctrl + Shift + M`, `B + C`, `F11 + F12`, ou
    só `Shift`), gravado apertando a combinação;
  - **Tecla de mídia** (Play/Pause, próxima, anterior, parar, volume +/−, mudo);
  - **Digitar texto** (aceita quebra de linha → Enter);
  - **Mouse** (esquerdo, direito, meio, voltar, avançar, rolar ↑/↓);
  - **Abrir programa / arquivo / site / comando** (ex.: `notepad.exe`, `https://…`, `shutdown /h`);
  - **Botão do controle** (v0.4): A, B, X, Y, LB, RB, LT, RT, L3, R3, View, Menu ou direcional — ou
    vários juntos (combinação mantida enquanto segura). Fica gravado no controle, funciona em qualquer
    jogo e continua valendo com o app fechado. Cada perfil guarda sua mistura (ex.: R4 = L3 + R3 no
    controle e L4 = F12 no PC) e o app ativa o perfil do controle sozinho. Antes da primeira gravação
    o app guarda uma cópia da configuração do controle; "Restaurar configuração original do controle"
    fica nas configurações.
- **Como disparar:** uma vez ao apertar · manter pressionado enquanto segura (teclas e cliques) ·
  repetir enquanto segura (intervalo configurável, 30–5000 ms).
- Botões simultâneos funcionam (ex.: L4 + PL ao mesmo tempo).
- **Perfis**: vários conjuntos de ações (ex.: "Trabalho", "Jogo de corrida"), cada um com as ações dos
  4 botões. Troque pelo seletor no topo da janela ou pelo menu da bandeja.
- **Troca automática de perfil** (v0.5): ligue programas a um perfil (ex.: `eldenring.exe`); quando o
  programa fica em primeiro plano o perfil ativa sozinho ("automático") e, ao sair dele, o app volta
  para o perfil anterior. Uma troca feita à mão sempre vale.
- **Troca pelo controle** (v0.5): grave nas configurações uma combinação (ex.: View + Menu); segurá-la
  por 1 segundo passa para o próximo perfil, com notificação mostrando o nome.
- **Modo mouse** (v0.8): ligado por perfil (ex.: um perfil "Área de trabalho"), os analógicos viram
  mouse — você escolhe qual analógico move o ponteiro e o outro rola a página (para cima/baixo e para
  os lados); **A = clique esquerdo**, **B = clique direito** (segure para arrastar), **apertar o
  analógico de rolagem = clique do meio**; velocidade do
  ponteiro e da rolagem de 1 a 10. Funciona em todos os modos de conexão. **Atenção:** os jogos
  também recebem os analógicos e os botões A e B — use o modo mouse num perfil de área de trabalho e
  troque de perfil antes de jogar (sozinho pelo programa ou pela combinação do controle).
- **Pausar** todos os atalhos (e o modo mouse) pelo menu da bandeja ou nas configurações.
- Aviso automático (faixa na janela + notificação) quando o software oficial da 8BitDo está aberto.
- Reconexão automática quando o controle desliga/liga ou o dongle é removido, com notificação de
  "conectado" / "desconectado" (pode desligar nas configurações).
- Tema **claro, escuro ou seguindo o Windows**.
- Opção **Executar como administrador**, para os atalhos funcionarem também em programas abertos como
  administrador (ex.: Gerenciador de Tarefas).

## Requisitos de uso

| Requisito | Detalhe |
|---|---|
| Windows 10/11 x64 | Instalador ou executável portátil; os dois já incluem o .NET (nada mais para instalar). |
| Conexão | Dongle 2.4G ou cabo USB-C (modo XInput: tudo funciona). Desde a v0.7 também **DirectInput** (dongle, ligar com Home + B) e **Bluetooth**: as ações no PC funcionam, mas "Botão do controle" não (esses modos não têm o canal de configuração). |
| **Modo XInput** | Recomendado: ligue o controle segurando **só o Home**. Com o cabo o controle fica sempre em XInput. |
| **Extras em "N"** | No software da 8BitDo, deixe L4, R4, PL e PR **sem mapeamento ("N") nos 3 perfis**. O dongle informa o estado *depois* do mapeamento: se um extra estiver mapeado para outro botão, o app enxerga esse outro botão (e o jogo também). |
| Software oficial fechado | O app da 8BitDo e o BackBinds usam o mesmo canal do dongle e podem se atrapalhar. |

### Instalar

Baixe em [Releases](../../releases). Há duas formas, com as mesmas funções:

- **Instalador** (`UltimateBackBinds-Setup-<versão>.exe`, recomendado): instala em
  `C:\Program Files\Ultimate BackBinds`, cria o atalho no menu Iniciar e aparece em
  "Aplicativos instalados" para desinstalar. Pede confirmação de administrador (UAC) **uma vez**, na
  instalação. Com ele, "Executar como administrador" + "Iniciar com o Windows" abre o app como
  administrador **sem pedir confirmação** a cada logon. Atualizações: desde a 0.8.2 o app avisa
  quando sai uma versão nova e instala com um clique em **Atualizar** (veja *Atualizações e
  privacidade* abaixo); também dá para rodar o instalador novo (ele fecha o app aberto). Desinstalar
  remove o início automático e mantém a sua configuração.
- **Portátil** (`UltimateBackBinds-win-x64.zip`): um único `.exe`, roda de qualquer pasta, sem instalar.
  No modo administrador o Windows pede confirmação a cada início.

O Windows pode mostrar "O Windows protegeu o computador" (SmartScreen), porque o app ainda não é
assinado digitalmente: clique em **Mais informações → Executar assim mesmo**.

### Atualizações e privacidade

A procura por atualizações é o **único** acesso à rede do app. Uns 30 segundos depois de abrir e
depois uma vez por dia, ele pergunta à API do GitHub qual é a última versão publicada deste
repositório. Esse pedido não leva conta, cookie nem identificador, só o nome e a versão do app no
User-Agent. Quando há versão nova, aparece uma notificação e um aviso na tela inicial. Nada é baixado
até você clicar em **Atualizar**. Aí ele baixa o instalador da versão publicada aqui, confere o
SHA-256 com o `SHA256SUMS.txt` da versão e o roda em modo silencioso. O Windows pede confirmação de
administrador uma vez, a não ser que o app já esteja rodando como administrador. O instalador fecha o
app e o abre de novo na versão nova. O GitHub vê o seu endereço IP, como em qualquer acesso à web. A cópia portátil só mostra o link da página da
versão. Para desligar: **Configurações → Geral → Procurar atualizações automaticamente**; **Procurar
agora** continua funcionando. O hash prova que o arquivo chegou inteiro, não quem o gerou: o app
ainda não tem assinatura de código.

## Como usar

1. Abra o **Ultimate BackBinds**. O status no topo deve mostrar **"Conectado pelo dongle 2.4G"**.
2. **Escolha um botão:** clique nele na figura do verso do controle (ou no rótulo ao lado), ou
   **aperte o botão extra no controle** com a janela em foco. O editor abre à direita;
   **← Voltar** (ou **Esc**) volta para a tela inicial.
3. Em **"O que fazer"**, escolha a ação. Para **atalho de teclado**, a gravação abre sozinha:
   **segure as teclas juntas e solte** — ela é gravada quando você solta a primeira. Vale qualquer
   combinação, não só Ctrl/Shift/Alt/Win mais uma tecla (ex.: **B + C**, **F11 + F12**). Atalhos do Windows como
   **Win**, **Win + Tab** e **Alt + Tab** são gravados sem disparar. **Esc** sempre cancela; para usar
   o próprio Esc no atalho, clique em **Usar Esc**. Não há contagem regressiva: o app espera você apertar.
4. Escolha **como disparar** (uma vez / manter / repetir).
5. Pronto — tudo salva na hora. Use **Testar** para disparar sem o controle (para teclado/mouse/texto
   ele espera 3 s para você trocar para a janela de destino).
6. Feche ou minimize a janela: o app continua na **bandeja**. Com a janela **em foco**, os botões extras
   só selecionam (não disparam), de propósito, para não "digitar" dentro do próprio app.

Menu da bandeja: **Abrir · Perfil ▸ · Pausar atalhos · Sair**. Clique simples no ícone abre a janela.
**Configurações** (canto superior direito): pausar atalhos, desvincular todos os botões do perfil,
tema, iniciar com o Windows, fechar para a bandeja, notificações de conexão, cópia da configuração e
executar como administrador.

**Cópia da configuração:** "Salvar cópia…" grava perfis, ações e preferências num arquivo `.json`
(para levar a outro PC ou guardar). "Carregar cópia…" confere o arquivo, pede confirmação e substitui a
configuração atual — que antes fica guardada como `config.json.pre-import-<data>.bak` na pasta do app.
"Executar como administrador" nunca vem do arquivo.

**Apoie o projeto:** se o app te ajudou, dá para pagar um café ao desenvolvedor em
[buymeacoffee.com/dsgio](https://buymeacoffee.com/dsgio) (link em Configurações → Sobre).

**Perfis:** o seletor "Perfil" no topo mostra o perfil em uso; o botão de lápis ao lado abre
**Perfis**, onde dá para criar, renomear, duplicar, excluir e escolher o perfil em uso. As ações que
você já tinha ficam no perfil **"Padrão"**.

Se o controle não estiver conectado, a janela mostra só as instruções para conectar
(dongle na USB, chave em 2.4G, ligar segurando Home) e volta sozinha quando ele conectar.

### Programas abertos como administrador

O Windows não deixa um programa comum enviar teclas ou cliques para janelas abertas como
administrador (Gerenciador de Tarefas, alguns jogos e launchers). Para isso funcionar, ligue
**Configurações → Executar como administrador**: o Windows pede confirmação (UAC) e o app reabre.
Instalado pelo **instalador**, "Iniciar com o Windows" abre o app como administrador sem pedir
confirmação (uma tarefa agendada que só aponta para a cópia em `C:\Program Files`). Na versão
**portátil**, o Windows pede confirmação (UAC) cada vez que o app inicia como administrador — de
propósito: iniciar como administrador sem pedir só é seguro numa instalação dentro de
`C:\Program Files`; fora disso, outro programa poderia se aproveitar para ganhar acesso de
administrador sem pedir. Se recusar o pedido, o app abre normal e pergunta de novo na
próxima vez. A opção só aparece para contas de administrador do Windows.
Nesse modo, **"Abrir programa / comando" continua abrindo os programas como usuário normal** (sem
administrador), para que ninguém use a configuração do app como atalho para ganhar acesso de
administrador. Mesmo assim, rodar qualquer app como administrador amplia o que um programa malicioso
na sua conta poderia fazer; por isso a opção vem desligada — ligue só se precisar dos atalhos em
janelas de administrador. A solução definitiva planejada é uma versão assinada e instalada que alcança
essas janelas sem precisar de administrador.

## Interface

A tela inicial é o **verso do controle**, como na vista "Back" do app oficial (espelhada: R4 e PR à
esquerda, L4 e PL à direita). Só os 4 botões extras ficam destacados; cada um tem um rótulo com a ação
atual. Eles acendem enquanto estão pressionados. O editor e as configurações abrem num painel à direita.

Capturas com a interface em inglês (a interface segue o idioma do Windows ou o escolhido em
Configurações):

![Tela inicial e editor](docs/images/editor.png)

![Perfis com o Modo mouse](docs/images/profiles-mouse-mode.png)

## Compilar, rodar e publicar

Pré-requisito para **compilar**: .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`).
Não há pacotes NuGet externos — só o SDK.

```powershell
# compilar tudo (app + ferramentas)
dotnet build UltimateBackBinds.slnx -c Release

# rodar em desenvolvimento
src\UltimateBackBinds\bin\Release\net10.0-windows\UltimateBackBinds.exe
src\UltimateBackBinds\bin\Release\net10.0-windows\UltimateBackBinds.exe --minimized   # só bandeja

# gerar as versões para distribuir (versão lida do .csproj)
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
#   -> dist\win-x64\UltimateBackBinds.exe            portátil: um único .exe com o .NET (~72 MB)
#   -> dist\UltimateBackBinds-win-x64.zip             o portátil compactado
#   -> dist\UltimateBackBinds-Setup-<versão>.exe      instalador (Inno Setup)
```

O instalador precisa do **Inno Setup 6** (`winget install JRSoftware.InnoSetup`); o script
`installer\UltimateBackBinds.iss` é compilado a partir de uma publicação em pasta
(`dist\win-x64-installer-files`).

Arquivos do usuário: configuração em `%APPDATA%\UltimateBackBinds\config.json`,
log em `%APPDATA%\UltimateBackBinds\log.txt`. "Iniciar com o Windows" grava em
`HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (sem precisar de administrador); no modo
administrador usa a tarefa agendada `UltimateBackBinds-<SID do usuário>` (Agendador de Tarefas, "ao
fazer logon"), criada só quando o app está instalado em `C:\Program Files`.

## Estrutura do repositório

```
ultimate-backbinds/
  README.md, README.pt-BR.md     visão geral (inglês / português)
  LICENSE, THIRD-PARTY-NOTICES.md
  UltimateBackBinds.slnx         solution (.NET 10)
  scripts/publish.ps1            release self-contained single-file
  src/UltimateBackBinds/         o aplicativo (WPF + bandeja WinForms)
    App.xaml(.cs)                inicialização, instância única, ciclo de vida
    Core/                        modelo, config, motor de bindings, envio de input, log, autostart
    Device/                      acesso HID ao dongle (protocolo 8BitDo)
    UI/                          janela principal, diálogo de gravação, bandeja, ícone
  tools/                         verificações offline (*Check) e sondas de diagnóstico só de leitura
    HidReportMonitor/            diagnóstico passivo: lista coleções HID 8BitDo e loga relatórios
    DongleProtocolProbe/         diagnóstico do protocolo: identifica o dongle e loga a máscara de botões
  installer/                     script do Inno Setup
  docs/specification.md          especificação do produto e técnica
  docs/research/                 protocolo detalhado + capturas reais dos testes
  docs/images/                   capturas usadas nos READMEs
```

## Como funciona por dentro

```
 Dongle 2.4G (HID fornecedor, page 0xFF7A)
        │  pedido "ler botões" ~100×/s, resposta com máscara u32
        ▼
 DongleReader  (thread própria, E/S overlapped com timeout, reconexão)
        │  MaskChanged(uint)
        ▼
 BindingEngine (detecta borda de pressão/soltura por botão; once / hold / repeat)
        │                                   │ ButtonStateChanged / ActionFired
        ▼                                   ▼
 InputSender (SendInput: teclas por scancode,  MainWindow (verso do controle, editor, config.)
 mídia por VK, texto Unicode, mouse)          TrayIcon (Abrir / Pausar / Sair)
 Launcher (ShellExecute; fallback cmd /c)
```

- **Leitura:** `Device/DongleReader.cs` procura a interface HID com VID `0x2DC8`, usage page `0xFF7A`
  e relatórios de 64 bytes; abre em modo overlapped; identifica o dongle e entra num laço de consulta
  a cada ~8 ms (`timeBeginPeriod(1)`). Toda escrita/leitura tem timeout de 250 ms. Após 25 consultas sem
  resposta → status "sem resposta" e todos os botões são soltos; após ~600 → reabre o dispositivo.
- **Motor:** `Core/BindingEngine.cs` compara a máscara nova com a anterior para cada um dos 4 bits.
  "Manter" envia *key down* ao apertar e *key up* ao soltar; "Repetir" usa um `Timer`. Pausar ou trocar
  o binding solta tudo que estiver pressionado. Tudo sob um único lock.
- **Envio:** `Core/InputSender.cs` usa `SendInput`. Teclas comuns vão por **scancode** (jogos que leem
  raw input/DirectInput aceitam melhor); teclas de mídia/volume vão por virtual-key; texto vai como
  Unicode. Nomes de teclas exibidos usam o layout atual do teclado (`GetKeyNameText`).
- **Interface:** WPF com o tema Fluent do .NET (claro/escuro trocado em tempo de execução por
  `UI/ThemeManager.cs`, cores em `UI/Themes/*.xaml`); bandeja e notificações via WinForms
  `NotifyIcon`; ícone desenhado em tempo de execução. Instância única (`Core/SingleInstance.cs`: mutex
  + evento nomeado com permissões que funcionam entre instância normal e de administrador).
- **Gravação de atalho:** `UI/KeyboardCaptureHook.cs` instala um hook de teclado de baixo nível só
  enquanto a janela de gravação está aberta, para que Win/Alt+Tab sejam gravados e não executados.
- **Configuração:** JSON legível (`System.Text.Json`, enums como texto), gravado a cada alteração de forma
  atômica (arquivo temporário + move).

## Protocolo do dongle

Descoberto a partir do software oficial (descompilação + desmontagem da DLL nativa) e **validado em
hardware real**. Detalhes, metodologia e capturas: [`docs/research/dongle-protocol.md`](docs/research/dongle-protocol.md).

Interface: dongle `VID 0x2DC8 / PID 0x310B` (modo XInput), interface `MI_02`, usage page `0xFF7A`,
relatórios de entrada e saída de 64 bytes (o primeiro byte enviado é o report ID `0x81`).

| Função | Pedido (64 bytes, resto zero) | Resposta |
|---|---|---|
| Identificar | `81 04 00 01` | `02 04 04 00 00 01 …` — firmware = `[18..19]`/100 (ex.: `0x006A` = 1.06); sub-PID = `[22..23]` (`0x6013`) |
| Ler botões | `81 04 03 00 23 01` | `02 04 04 00 03 00 <len=12> …` — a partir do byte 18: máscara u32 LE, analógicos (4 B), gatilhos (2 B), 2 B |
| Modo | `81 04 05 01` | `02 04 04 00 05 01 …` — byte 18 = 1 no modo XInput |

Bits da máscara (estado **depois** do mapeamento do firmware):

| Botão | Bit | Saída interna |
|---|---|---|
| PR | `0x02000000` | P1 |
| PL | `0x04000000` | P2 |
| L4 | `0x00200000` | P3 |
| R4 | `0x40000000` | P4 |
| A (referência) | `0x00002000` | — |
| R3 (referência) | `0x00000004` | — |

⚠ **Comandos que travam a escrita** (o dongle não responde e o `WriteFile` fica pendente):
qualquer `81 05 …` e o "versão do controle" `81 04 21 01 00 00 06`. Por isso toda E/S tem timeout.
O comando `Reportstate` (`81 04 07 00 <0|1> 00`) existe no app oficial (usado na gravação de macros),
**não é necessário** e nunca foi testado aqui.

## Modos do controle

| | **XInput** (liga com Home, ou cabo) | **DirectInput** (liga com Home + B) / **Bluetooth** (chave em BT) — v0.7 |
|---|---|---|
| Como os jogos veem | Controle Xbox (melhor compatibilidade) | Controle genérico (muitos jogos precisam do Steam) |
| Botões extras | Invisíveis para jogos; o app lê pelo canal da 8BitDo | Viram botões HID comuns: `joy.cpl` mostra L4 = 17, R4 = 18, PL = 6, PR = 3 |
| Leitura pelo app | Protocolo da 8BitDo (lê e grava "Botão do controle") | Relatório padrão de gamepad, **só leitura** (mesmo formato no DirectInput e no Bluetooth) |

## Decisões de design

| Decisão | Por quê |
|---|---|
| App separado em segundo plano, não firmware | O firmware só aceita saídas de gamepad; não dá para gravar teclado/comando nele. |
| Lê pelo canal de fornecedor do dongle, sem trocar modo do controle | Validado: funciona no modo XInput que o usuário já usa, o jogo continua vendo o controle normalmente e os extras em "N" não vazam para o jogo. |
| Gravação mínima no controle (v0.4), só para "Botão do controle" | Mesmos comandos do app oficial, testados em hardware; cópia de segurança antes, conferência depois de cada gravação e restauração. Nada de macros, firmware ou outros botões. |
| Sem DLLs da 8BitDo | Código próprio, x64, redistribuível; nenhum binário proprietário no repositório. |
| E/S sempre com timeout | Alguns comandos travam a escrita (ver protocolo). |
| Com a janela em foco, botões só selecionam | Evita disparar atalhos dentro do próprio app enquanto configura. |
| Teclas por scancode | Mais jogos aceitam input sintético por scancode do que por virtual-key. |
| Publicação self-contained: instalador + portátil (0.8.1) | Sem instalar runtime. O instalador (Inno Setup, em Program Files) permite iniciar como administrador sem UAC a cada logon; o portátil continua "baixar e rodar". |
| Interface em português, inglês e espanhol (v0.6) | Segue o idioma do Windows, com opção em Configurações. |
| Confere o formato da memória do controle antes de gravar (v0.7) | Outro firmware pode organizar a memória de outro jeito: se não bater com o formato conhecido, nada é gravado. |

## Limitações conhecidas

- Só o **Ultimate 2 Wireless** (sub-PID `0x6012`/`0x6013`). Testado com o controle no firmware 1.10 e o dongle no 1.06 (pelo cabo o app mostra a versão do controle);
  recomenda-se atualizar controle e dongle pelo app oficial da 8BitDo antes do primeiro uso.
- Em **DirectInput** e **Bluetooth**, "Botão do controle" não pode ser aplicado (fica guardado e é
  aplicado na próxima conexão em XInput).
- Janelas rodando **como administrador** só recebem as ações com a opção "Executar como administrador"
  ligada (e então "Abrir programa" também abre como administrador).
- Ctrl + Alt + Del e Win + L não podem ser gravados como atalho (o Windows os trata antes de qualquer app).
- Jogos com **anti-cheat** podem ignorar ou desconfiar de input sintético.
- Atraso típico de ~10 ms (consulta a cada ~8 ms + ida e volta USB).
- Um extra remapeado para botão do controle não chega mais ao app (o controle envia os botões de destino): ele não acende nem se seleciona na figura.
- O Reset do app oficial deixa A↔B e X↔Y trocados nos perfis personalizados do controle; o BackBinds corrige a tabela ao ativar o perfil.
- O **modo mouse** não esconde os analógicos nem A/B dos jogos (isso exigiria um driver): o jogo em
  primeiro plano também recebe esses comandos.
- Sem **bateria** ou **outros controles** ainda.

## Estado atual e próximos passos

**Feito (2026-12-01):**
- Engenharia reversa do protocolo e validação em hardware (identificação, leitura dos 4 extras, combinações).
- v0.1 do app: leitura, motor de bindings, todos os tipos de ação, interface, bandeja, autostart, config, log.
- Build sem avisos; publish single-file testado (abre e conecta ao dongle).

- v0.1 testada pelo autor: ações simples funcionaram nos modos uma vez e manter.
- v0.2 (ajustes do teste): tela inicial com o verso do controle, botão Voltar, tela de "controle não
  encontrado", notificações, aviso do software oficial na bandeja, Esc sempre cancela + "Usar Esc",
  gravação de Win/Alt+Tab sem disparar, modo administrador opcional, tema claro/escuro/sistema.

- v0.2 testada pelo autor: todos os testes passaram.
- v0.3: perfis; pausar e "fechar para a bandeja" nas configurações; desvincular todos; textos menores;
  setas/Home/End/Page Up/Down gravadas e enviadas corretamente (antes saíam como Num 4/6…); no modo
  administrador, "Abrir programa" abre como usuário normal.

- v0.4: "Botão do controle" com combinações, por perfil, aplicado automaticamente no controle
  (protocolo de gravação verificado em hardware em 2026-12-01).

- v0.3 e v0.4 testadas pelo autor em 2026-12-01: todos os testes passaram.
- 0.4.1: cópia da configuração (salvar/carregar) e link de apoio só em Configurações → Sobre.
- v0.5: troca automática de perfil pelo programa em foco e troca pelo controle (troca por programa
  testada pelo autor em 2026-12-02).
- v0.6: tradução PT/EN/ES; 0.6.1 clique do mouse igual ao botão real; 0.6.2 avisos de troca agrupados
  e "Silenciar todas as notificações do app".
- v0.7 (2026-12-02): DirectInput e Bluetooth (sessão de testes com o controle em cada modo; o cabo usa o
  caminho XInput), LT/RT nas combinações, conferência da memória do controle antes de gravar; 0.7.2
  Bluetooth sem desconexões falsas (validada).
- v0.8 (2026-12-07): **Modo mouse** por perfil (analógicos como ponteiro e rolagem, A/B como cliques).
- 0.8.1 (2026-12-07): **instalador** (Inno Setup) — instalação, atualização e desinstalação testadas
  no PC do autor; telas em inglês e espanhol conferidas (sem textos faltando ou cortados).

**Em validação:** Modo mouse (0.8) no XInput e no Bluetooth.

**Roadmap (ordem sugerida):**
1. **Diagnóstico** em Configurações: gravar alguns segundos do que o controle envia, para quem tiver
   outro firmware.
2. **Bateria** — o canal do dongle não expôs bateria com os comandos conhecidos; XInput só dá 4 níveis; em DirectInput/Bluetooth o relatório do controle já traz a porcentagem (sessão de testes 2026-12-02).
   Ideia: capturar o tráfego USB do Steam (USBPcap + Wireshark) se ele mostrar porcentagem.
3. Macros (do controle e de teclado/mouse) — protocolo de macro já mapeado, fora do escopo por enquanto.
4. Outros modelos 8BitDo — ex.: uma configuração que pede para apertar cada botão extra, para o app
   aprender onde ele está; sem aparelho para testar por enquanto.

Relatos de problemas são bem-vindos em [Issues](../../issues) — informe o modelo, o modo de conexão
e, se possível, o `%APPDATA%\UltimateBackBinds\log.txt`.
