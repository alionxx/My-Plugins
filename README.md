# My Plugins

Meus plugins de FINAL FANTASY XIV para o [Dalamud](https://dalamud.dev).

## Instalar no jogo

1. Digite `/xlsettings` no chat e abra a aba **Experimental**.
2. Em **Custom Plugin Repositories**, cole o endereço abaixo, clique em **+** e salve:

   ```
   https://raw.githubusercontent.com/alionxx/My-Plugins/dist/repo.json
   ```
3. Digite `/xlplugins` e procure o plugin pelo nome.

## Criar um plugin

Precisa do [.NET SDK 10](https://dotnet.microsoft.com/download) e de ter aberto o jogo pelo XIVLauncher com Dalamud pelo menos uma vez.

```powershell
powershell -ExecutionPolicy Bypass -File scripts/novo-plugin.ps1 -Nome MeuPlugin -Titulo "Meu Plugin"
dotnet build plugins/MeuPlugin
```

## Testar antes de publicar

Em `/xlsettings` > **Experimental** > **Dev Plugin Locations**, adicione o caminho completo de
`plugins\MeuPlugin\bin\x64\Debug\MeuPlugin.dll`. Depois ative o plugin em `/xlplugins` > **Dev Tools**.

## Publicar

1. Aumente `<Version>` no `.csproj` do plugin.
2. Faça commit e push para `main`.

O GitHub Actions compila tudo e atualiza o branch `dist`, de onde o jogo baixa.

## Quando sair um patch grande

Se o nível de API do Dalamud mudar, atualize a versão de `Dalamud.NET.Sdk` em `global.json`,
corrija o que deixar de compilar, aumente as versões e publique de novo.
