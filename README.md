# Gestor de Telas

Aplicativo Windows em C# e WPF que reúne duas ferramentas numa janela com duas abas e um único ícone na bandeja:

- **Tela portátil**: escolher a tela de destino, trazer janelas, faixa de atalhos e teclado virtual com abertura automática ao tocar em campos de texto.
- **Controle de telas**: ativar e desativar monitores, ajustar resolução, Hz, HDR, orientação, posição e tela principal, restaurar o layout e iniciar com o Windows.

Na aba **Controle de telas**, a lista de monitores e os ajustes (mapa, resolução, Hz, HDR, orientação e posição) ficam na mesma página, um abaixo do outro. **Ajustar** ao lado de uma tela a seleciona nos ajustes. A confirmação de manter ou reverter os ajustes aparece sobre a própria seção de ajustes.

As alterações de monitor mantêm a confirmação e a reversão automática, inclusive se o aplicativo travar. Ctrl + Alt + F10 restaura o layout original em qualquer aba. Ctrl + Alt + F9 abre o menu do monitor sobre a tela onde está o mouse, com brilho, contraste, cores, HDR e perfis. Os dois atalhos podem ser trocados ou removidos no rodapé da aba **Controle de telas**. Fechar a janela mantém o app na bandeja; **Sair** encerra tudo.

A organização das telas agora é gravada na configuração persistente do Windows, para ser mantida ao voltar da suspensão. Se você usou uma versão anterior, aplique novamente a organização desejada em **Controle de telas → Aplicar ajustes**; mesmo um layout já ativo será salvo. Cancelar uma mudança restaura também a configuração persistente anterior.

O teclado também aceita digitar deslizando o dedo sobre as letras. O traço é comparado com o desenho de cada palavra de uma lista com frequência de uso, e as outras opções aparecem numa faixa acima das teclas. Parar o dedo um instante sobre uma letra obriga a palavra a contê-la. A lista funciona offline e tem licença própria: veja `src/TelaPortatil/Assets/palavras-pt-br.LEIAME.txt`.

## Requisitos

- Windows 10 ou 11 com o SDK do .NET 10 instalado.
- Tela sensível ao toque para utilizar os recursos de toque.
- Monitor que aceite DDC/CI para ajustar brilho, contraste e cores pelo app.

A interface existe só em português.

## Executar

Abra `iniciar.bat` ou execute no PowerShell, na pasta do projeto:

```powershell
.\iniciar.ps1
```

O script publica a aplicação em Release na pasta `dist` e abre `dist/TelaPortatil.exe`. Nas próximas vezes, esse executável pode ser aberto diretamente. Mantenha a pasta `dist` completa.

O painel de monitores fica neste repositório, em `src/ControleTelas`, como referência de projeto; o app unificado não abre uma segunda aplicação. Detalhes do painel em [docs/controle-telas.md](docs/controle-telas.md).

## Administrador e privacidade

A opção **Executar como administrador**, no menu da bandeja, vem desligada. Ela serve para o Alt+Tab, o teclado e a movimentação de janelas alcançarem também as janelas abertas como administrador, como o Gerenciador de Tarefas.

Ligada, ela pede a permissão do Windows (UAC) e cria duas tarefas agendadas, `TelaPortatil_Interactive` e `TelaPortatil_Tray`, que depois abrem o app elevado sem novo aviso. **Isso tem um risco:** se o executável fica numa pasta que a sua conta pode alterar, outro programa da mesma conta pode trocá-lo e ganhar administrador. Só ligue a opção com a pasta `dist` num lugar protegido, como `Program Files`.

Desligar a opção remove as tarefas. Se o app não estiver elevado nesse momento, o Windows pode recusar a remoção sem aviso; confira no Agendador de Tarefas.

O app usa ganchos globais do Windows:

- **Teclado**: para perceber Alt+Tab e Win+Tab e abrir o alternador do app. Só fica ativo com uma dessas substituições ligada.
- **Mouse e toque**: para saber quando um toque caiu num campo de texto e abrir o teclado virtual. Só fica ativo com a abertura automática do teclado ligada.

O que você digita não é gravado.

## Verificar

```powershell
dotnet build tests/TelaPortatil.Tests/TelaPortatil.Tests.csproj -c Release --artifacts-path artifacts/unificado -m:1
dotnet artifacts/unificado/bin/TelaPortatil.Tests/release/TelaPortatil.Tests.dll
dotnet artifacts/unificado/bin/TelaPortatil.Tests/release/TelaPortatil.Tests.dll --integration-checks artifacts/integracao-visual
dotnet build tests/ControleTelas.Tests/ControleTelas.Tests.csproj -c Release --artifacts-path artifacts/controle-telas -m:1
dotnet artifacts/controle-telas/bin/ControleTelas.Tests/release/ControleTelas.Tests.dll
```

Os testes do painel de monitores (`ControleTelas.Tests`) não alteram as telas.

Verificações ao vivo, que precisam de duas telas com escalas diferentes:

- `--move-live <pasta>` abre um Edge InPrivate com perfil temporário, move a janela entre as telas com o mesmo código do Alt+Tab e confere se o tamanho lógico se mantém.
- `--watch-live <pasta>` move uma janela do Edge InPrivate e confere se o vigia distingue uma mudança feita por outro processo de um redimensionamento pelo laço do Windows (o mesmo de quando o usuário arrasta a borda).
- `--move-probe <processo>` move uma janela já aberta desse processo para a outra tela e de volta, mostrando cada tamanho e DPI pelo caminho e o log gerado. Depois devolve a janela ao lugar original.

## Log de execução

O app grava sempre um log por dia em `%LOCALAPPDATA%\TelaPortatil\logs\AAAA-MM-DD.log`. Ele guarda os últimos 14 dias, com limite de 8 MB por dia, e registra:

- início e saída do app, com as telas, escalas e áreas úteis;
- mudanças na configuração das telas;
- cada movimento de janela, fase por fase, e se o tamanho continuou o mesmo 1,5 s depois;
- por 3 minutos depois de cada movimento, toda mudança de tamanho ou posição dessa janela, marcada como `USUÁRIO` (arrasto ou borda puxada) ou `SEM arrasto` (o próprio app, atalho de teclado ou outra ferramenta), com o app em foco;
- sessões e ativações do Alt+Tab;
- erros não tratados.

Títulos de janela e texto digitado não são gravados. O log guarda nomes de apps, de monitores e de áreas de trabalho, além da pasta do programa, que pode conter o seu nome de usuário: revise o arquivo antes de anexá-lo a uma issue. O rastreamento detalhado de entrada continua opcional, com `--trace-input`.

## Estrutura

- `src/TelaPortatil`: aplicação WPF.
- `src/ControleTelas`: painel de monitores (lista, ajustes, confirmação e restauração), usado pela aba Controle de telas.
- `tests/TelaPortatil.Tests`: verificações automatizadas e utilitários de teste.
- `tests/ControleTelas.Tests`: testes do painel de monitores.
- `docs`: documentação do painel de monitores.

O executável, as pastas de código e a pasta de preferências se chamam `TelaPortatil`, o nome anterior do app.

Builds, logs e artefatos temporários ficam fora do versionamento. As preferências de toque continuam em `%LOCALAPPDATA%\TelaPortatil\settings.json`; os layouts e o catálogo de monitores continuam no diretório de dados do Controle de Telas. A opção **Iniciar com o Windows** da aba Controle de telas registra o executável unificado com `--tray`.

## Créditos

As interfaces internas de áreas de trabalho virtuais usam os GUIDs e nomes documentados em [MScholtes/VirtualDesktop](https://github.com/MScholtes/VirtualDesktop) (licença MIT).

## Licença

O código está sob a licença [MIT](LICENSE). A exceção é a lista de palavras `src/TelaPortatil/Assets/palavras-pt-br.txt`, sob [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/): veja a origem e as alterações em `src/TelaPortatil/Assets/palavras-pt-br.LEIAME.txt`.
