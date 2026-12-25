# Desenvolvimento

O app é feito em C# e WPF, com .NET 10, sem pacotes de terceiros. O uso está no [README](../README.md).

## Estrutura

- `src/TelaPortatil`: o aplicativo (Alt+Tab, Win+Tab, teclado, faixa de atalhos e bandeja).
- `src/ControleTelas`: o painel de monitores, usado pela aba **Controle de telas**. O guia dele está em [controle-telas.md](controle-telas.md).
- `tests/TelaPortatil.Tests`: verificações automatizadas e utilitários de teste.
- `tests/ControleTelas.Tests`: testes do painel de monitores.

O executável, as pastas de código e a pasta de preferências se chamam `TelaPortatil`, o nome anterior do app. Builds, logs e artefatos temporários ficam fora do versionamento.

As preferências ficam em `%LOCALAPPDATA%\TelaPortatil\settings.json`; os layouts, o brilho, os perfis e o cadastro de monitores, em `%LOCALAPPDATA%\ControleTelas`.

## Compilar

`iniciar.bat` roda `iniciar.ps1`, que fecha o app aberto (à força, se ele não sair em 3 segundos), publica em Release na pasta `dist` e o abre. A pasta `dist` pode ser levada para outro PC com o .NET Desktop Runtime 10.

## Linha de comando

- `--tray`: abre só na bandeja.
- `--exit`: fecha o app que está aberto.
- `--no-elevate`: ignora a opção de administrador nesta vez.
- `--trace-input`: grava um rastreamento detalhado da entrada em `input-diagnostics.log`, na pasta do executável, por até 10 minutos.

## Verificar

```powershell
dotnet build tests/TelaPortatil.Tests/TelaPortatil.Tests.csproj -c Release --artifacts-path artifacts/unificado -m:1
dotnet artifacts/unificado/bin/TelaPortatil.Tests/release/TelaPortatil.Tests.dll
dotnet artifacts/unificado/bin/TelaPortatil.Tests/release/TelaPortatil.Tests.dll --integration-checks artifacts/integracao-visual
dotnet build tests/ControleTelas.Tests/ControleTelas.Tests.csproj -c Release --artifacts-path artifacts/controle-telas -m:1
dotnet artifacts/controle-telas/bin/ControleTelas.Tests/release/ControleTelas.Tests.dll
```

Os testes do painel de monitores (`ControleTelas.Tests`) não alteram as telas.

Verificações ao vivo, opções de `TelaPortatil.Tests.dll`. Elas mexem em janelas de verdade e precisam de duas telas com escalas diferentes:

- `--move-live <pasta>` abre um Edge InPrivate com perfil temporário, move a janela entre as telas com o mesmo código do Alt+Tab e confere se o tamanho lógico se mantém.
- `--watch-live <pasta>` move uma janela do Edge InPrivate e confere se o vigia distingue uma mudança feita por outro processo de um redimensionamento pelo laço do Windows (o mesmo de quando o usuário arrasta a borda).
- `--move-probe <processo>` move uma janela já aberta desse processo para a outra tela e de volta, mostrando cada tamanho e DPI pelo caminho e o log gerado. Depois devolve a janela ao lugar original.

## Imagens do README

As imagens de `docs/imagens` são desenhadas fora da tela, com janelas e monitores fictícios. Para refazê-las:

```powershell
dotnet artifacts/unificado/bin/TelaPortatil.Tests/release/TelaPortatil.Tests.dll --readme-images docs/imagens
dotnet artifacts/unificado/bin/TelaPortatil.Tests/release/TelaPortatil.Tests.dll --readme-panel-images docs/imagens
```

## Log de execução

O app grava sempre um log por dia em `%LOCALAPPDATA%\TelaPortatil\logs\AAAA-MM-DD.log`. Ele guarda os últimos 14 dias, com limite de 8 MB por dia, e registra:

- início e saída do app, com as telas, escalas e áreas úteis;
- mudanças na configuração das telas;
- cada movimento de janela, fase por fase, e se o tamanho continuou o mesmo 1,5 s depois;
- por 3 minutos depois de cada movimento, toda mudança de tamanho ou posição dessa janela, marcada como `USUÁRIO` (arrasto ou borda puxada) ou `SEM arrasto` (o próprio app, atalho de teclado ou outra ferramenta), com o app em foco;
- sessões e ativações do Alt+Tab;
- erros não tratados.

Títulos de janela e texto digitado não são gravados. O log guarda nomes de apps, de monitores e de áreas de trabalho, além da pasta do programa, que pode conter o seu nome de usuário: revise o arquivo antes de anexá-lo a uma issue.
