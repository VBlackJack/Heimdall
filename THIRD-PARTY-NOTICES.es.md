<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->

# Avisos sobre componentes de terceros

*También disponible en inglés: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) y en francés: [THIRD-PARTY-NOTICES.fr.md](THIRD-PARTY-NOTICES.fr.md).*

Heimdall se distribuye bajo la licencia Apache 2.0 (véase [LICENSE](LICENSE)).
Redistribuye los componentes de terceros que se indican a continuación, cada uno
bajo su propia licencia. Este archivo abarca lo que se entrega al usuario, y se
entrega con Heimdall, junto a los textos de licencia de la carpeta [licenses](licenses). Los
componentes utilizados únicamente para compilar o probar Heimdall se enumeran
por separado al final y no se redistribuyen.

Todas las licencias indicadas aquí se han leído en el propio componente, no se
han deducido: las licencias de NuGet proceden del elemento `<license>` del
archivo `.nuspec` de cada paquete, y las de los componentes incorporados al
repositorio, de sus textos de licencia originales. Véase
[Cómo se verifica este archivo](#cómo-se-verifica-este-archivo).
Un texto es una excepción: [licenses/gsudo.txt](licenses/gsudo.txt) se ha reconstruido
a partir de la línea de derechos de autor de `gsudo.exe` y de los términos MIT estándar,
y no es una copia del archivo original.

## Componentes incorporados al repositorio

Estos componentes están incluidos en el repositorio y se distribuyen dentro del instalador.

| Componente | Versión | Editor | Licencia | Proyecto de origen |
|---|---|---|---|---|
| PuTTY `plink.exe` | Release 0.83 | Simon Tatham | MIT | https://www.chiark.greenend.org.uk/~sgtatham/putty/ |
| gsudo `gsudo.exe` | 2.5.1 | Gerardo Grignoli | MIT | https://github.com/gerardog/gsudo |
| draw.io embed | 31.4.5 | JGraph Ltd | Apache-2.0 | https://github.com/jgraph/drawio |
| Microsoft Edge WebView2 SDK | 1.0.2903.40 | Microsoft Corporation | Propietaria, redistribuible | https://developer.microsoft.com/microsoft-edge/webview2/ |
| xterm.js (con addon-fit 0.10.0 y addon-webgl 0.18.0) | 5.5.0 | The xterm.js authors | MIT | https://github.com/xtermjs/xterm.js |
| noVNC | 1.5.0 | The noVNC Authors | MPL-2.0 | https://github.com/novnc/noVNC |
| pako | 1.0.3 | Nodeca | MIT / Zlib | https://github.com/nodeca/pako |
| Paquete del editor Milkdown | 7.23.0 | Milkdown | MIT (también incluye DOMPurify 3.5.1, MPL-2.0 OR Apache-2.0) | https://github.com/Milkdown/milkdown |

PuTTY tiene el copyright 1997-2026 de Simon Tatham. Solo se redistribuye
`plink.exe`, no el conjunto completo de herramientas PuTTY.

El árbol de draw.io situado en `src/Heimdall.App/Assets/drawio/` es un subconjunto
recortado de la distribución original; los elementos eliminados y los motivos
se documentan en [VENDORED.md](src/Heimdall.App/Assets/drawio/VENDORED.md).

### Los componentes sin licencia aprobada por la OSI

Los tres ensamblados de WebView2 de `src/Heimdall.App/lib/webview2/`
(`Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.Wpf.dll`,
`WebView2Loader.dll`) son componentes redistribuibles de Microsoft. Pueden
redistribuirse libremente según los términos de licencia del SDK de Microsoft
Edge WebView2, pero esa licencia es propietaria y no está aprobada por la OSI.
La edición Self-Contained también incluye el Fixed Version Runtime 159.0.4402.78
de Microsoft Edge WebView2, un segundo componente redistribuible de Microsoft. Las
dos ediciones incluyen los runtimes .NET y Windows Desktop, cuyos paquetes declaran
la licencia MIT. SQLite es de dominio público. Todos los demás componentes que
distribuye Heimdall tienen una licencia aprobada por la OSI.

Se señala expresamente porque los programas de firma de código para proyectos de
código abierto preguntan si el proyecto contiene componentes propietarios, y
WebView2 es la única respuesta que corresponde dar en el caso de Heimdall.

## Paquetes NuGet redistribuidos con la aplicación

Referencias directas de los proyectos distribuidos que se encuentran en `src/`.

| Paquete | Versión | Licencia |
|---|---|---|
| AvalonEdit | 6.3.1.120 | MIT |
| CommunityToolkit.Mvvm | 8.4.0 | MIT |
| FluentFTP | 55.1.0 | MIT |
| JsonSchema.Net | 7.4.0 | MIT |
| Konscious.Security.Cryptography.Argon2 | 1.3.1 | MIT |
| LibGit2Sharp | 0.32.0 | MIT |
| Microsoft.EntityFrameworkCore.Sqlite | 10.0.16 | MIT |
| Microsoft.Extensions.Caching.Memory | 10.0.16 | MIT |
| Microsoft.Extensions.DependencyInjection | 10.0.16 | MIT |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.16 | MIT |
| SQLitePCLRaw.bundle_e_sqlite3 | 3.0.5 | Apache-2.0 |
| SSH.NET | 2026.0.1 | MIT |
| System.Management | 10.0.16 | MIT |
| System.Security.Cryptography.ProtectedData | 10.0.16 | MIT |
| ThemeForge.Theme | 2.2.0 | Apache-2.0 |
| YamlDotNet | 18.1.2 | MIT |

`ThemeForge.Theme` lo publica el autor de Heimdall y también utiliza la licencia Apache-2.0.

Contando las dependencias transitivas, la aplicación distribuida incluye 38
paquetes distintos. La tabla anterior enumera las referencias directas; la lista
completa de dependencias, incluidas las versiones resueltas al compilar, se
obtiene mediante:

```bash
dotnet list src/Heimdall.App/Heimdall.App.csproj package --include-transitive
```

## No redistribuidos: solo para compilación y pruebas

Los proyectos de `tests/` hacen referencia a estos paquetes, que nunca se
entregan en el equipo del usuario. Se enumeran para completar la información,
no como aviso de redistribución.

| Paquete | Versión | Licencia |
|---|---|---|
| FlaUI.Core | 5.0.0 | MIT |
| FlaUI.UIA3 | 5.0.0 | MIT |
| FluentAssertions | 7.2.2 | Apache-2.0 |
| Microsoft.Extensions.TimeProvider.Testing | 10.11.1 | MIT |
| Microsoft.NET.Test.Sdk | 17.14.2 | MIT |
| Xunit.StaFact | 1.2.69 | MS-PL |
| coverlet.collector | 10.1.1 | MIT |
| xunit | 2.9.3 | Apache-2.0 |
| xunit.runner.visualstudio | 4.0.2 | Apache-2.0 |

## Cómo se verifica este archivo

Las licencias se leen en los componentes; nunca se dan por supuestas por su reputación:

- Paquetes NuGet: el elemento `<license type="expression">` del archivo `.nuspec`
  en la caché local de paquetes. `LibGit2Sharp` es anterior a ese elemento y
  declara `<license type="file">`, por lo que su licencia se leyó en el archivo
  `LICENSE.md` incluido en el paquete.
- `plink.exe` y `gsudo.exe`: la página de licencia del propio editor, contrastada
  con los metadatos de versión integrados en el binario.
- draw.io: la versión y la licencia registradas en `VENDORED.md`, junto con la
  información del proyecto de origen.
- xterm.js, noVNC, pako y el paquete de Milkdown: la versión y la licencia
  registradas en cada `VENDORED.md`, y la entrada DOMPurify del archivo de bloqueo
  del paquete.

Revise este archivo siempre que se añada o elimine una dependencia, se actualice
a una nueva versión principal o se renueve un binario de `Assets/` o `lib/`.

Última verificación: 2026-12-22, respecto al commit `7b85b77c`.
