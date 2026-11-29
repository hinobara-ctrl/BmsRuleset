# P1 · Adquisición y diagnóstico BMS/PMS

**P1 · PASS.** El prefijo autorizado observa los eventos raw que despacha la ventana del framework. El código de captura se activa explícitamente y P1 lo ejercita desde las pruebas de diagnóstico.

## Base y referencias

| Referencia | Versión y SHA |
| --- | --- |
| BmsRuleset | Base auditada `743e9cc923516aaf01687aa6f26e6542c9eaa0a2`, sobre [P0 `baa90712f4b33c547f43228ef1ef2c40e8efc4e0`](https://github.com/hinobara-ctrl/BmsRuleset/commit/baa90712f4b33c547f43228ef1ef2c40e8efc4e0) |
| osu!lazer | [2026.1115.0-lazer · `169c0208248cf562a7c75a7a431e51c0e3dac0a1`](https://github.com/ppy/osu/tree/169c0208248cf562a7c75a7a431e51c0e3dac0a1) |
| osu!framework | [2026.1114.0 · `ff1ae763ae01a0e8b0efb2fc32f7b9f7c283c800`](https://github.com/ppy/osu-framework/tree/ff1ae763ae01a0e8b0efb2fc32f7b9f7c283c800) |
| SDL3 | [3.5.0 · `ea7a2dabfd1ab6b0a5720568ffd207f5825e47f1`](https://github.com/libsdl-org/SDL/tree/ea7a2dabfd1ab6b0a5720568ffd207f5825e47f1) mediante [ppy.SDL3-CS 2026.1002.1](https://github.com/ppy/SDL3-CS/tree/442a5a2346600f574f654e95a12d6bf4305a4732) |
| SDL2 | [2.31.0 · `5d801799542ab4dc547142ba8f0afbf5a294e452`](https://github.com/libsdl-org/SDL/tree/5d801799542ab4dc547142ba8f0afbf5a294e452) mediante [ppy.SDL2-CS 1.0.741-alpha](https://github.com/ppy/SDL2-CS/tree/64b296a17ec93e60831745fd27a56eb3e0e40d79) |

## Decisión de captura

El prototipo `SDL_AddEventWatch` conservó las muestras ordinarias y distinguió dos mandos virtuales. En SDL3, una inserción con `SDL_PeepEvents(SDL_ADDEVENT)` seguida de `SDL_PushEvent` produjo «pulsar, soltar» en el framework y sólo «soltar» en el observador. Con la cola nativa llena, una pulsación real de un mando virtual llegó al observador y SDL la rechazó antes de entregarla al framework. Ambos casos mostraron cero desbordamientos de la cola de captura. SDL llama al watch antes de intentar encolar y la inserción directa evita el watch. [Contrato de SDL_AddEventWatch](https://wiki.libsdl.org/SDL3/SDL_AddEventWatch), [SDL_PushEvent en la revisión probada](https://github.com/libsdl-org/SDL/blob/ea7a2dabfd1ab6b0a5720568ffd207f5825e47f1/src/events/SDL_events.c).

El prefijo se instala sobre `HandleEvent` del backend de la ventana activa tras comprobar la firma. Lee los eventos Joystick antes del mapeo del framework y deja que el método original continúe. La cola acotada comparte almacenamiento entre backends, conserva el orden de despacho y cuenta sus propios descartes. El productor escribe estructuras de tamaño fijo. El lector puede drenar el registro para diagnóstico. Si aumenta el contador de descartes, el consumidor debe considerar discontinua la secuencia. La sesión se cierra al salir la ventana o al liberar la captura. [Despacho SDL3](https://github.com/ppy/osu-framework/blob/ff1ae763ae01a0e8b0efb2fc32f7b9f7c283c800/osu.Framework/Platform/SDL3/SDL3Window.cs#L529), [despacho SDL2](https://github.com/ppy/osu-framework/blob/ff1ae763ae01a0e8b0efb2fc32f7b9f7c283c800/osu.Framework/Platform/SDL2/SDL2Window.cs#L500).

El inventario recupera IDs activos, modelo, nombre y serie cuando SDL la expone. Los bindings SDL3 también exponen la ruta. En SDL2 las altas llevan un índice y se resuelven durante el despacho. Un índice inválido produce un alta sin ID, que permite al consumidor reconciliar el inventario. Las bajas y el movimiento usan el ID recibido. Las marcas de tiempo conservan la precisión nativa, en nanosegundos para SDL3 y en milisegundos convertidos a nanosegundos para SDL2. La marca SDL2 conserva el límite de su contador nativo de 32 bits. La selección persistente tras reconectar y la desambiguación por pulsación corresponden a P2.

## Evidencia automatizada

| Casos | Resultado esperado y obtenido |
| --- | --- |
| SDL3, dos mandos virtuales idénticos | Mismo modelo y dos IDs. Un evento raw por transición, dos mandos que usan el botón 0 y muestras de eje 123, −321, 32767 y −32768. El handler ordinario reduce las muestras pequeñas a 0. La baja seguida de una nueva conexión produce un ID diferente. |
| SDL2, dos mandos virtuales idénticos | Inventario previo y alta por índice, IDs diferentes, ejes 1200 y −1234 antes de la deadzone, baja con ID y alta con ID nuevo. El mismo botón genera un evento Joystick y otro Gamepad en SDL y sólo un evento de captura. |
| SDL3, un mando virtual DP | Catorce botones simultáneos y dos ejes con valores independientes bajo el mismo ID. La desconexión conserva ese ID. |
| Inyección sintética en SDL3 | Inserción directa y `SDL_PushEvent` producen «pulsar, soltar» en captura y framework. Dos productores en paralelo mantienen el orden observado por el framework. Con capacidad 16 se conservan 16 transiciones. Con capacidad 4 se conservan las primeras cuatro y se informan 12 descartes, mientras el framework recibe las 16. |
| SDL3 con cola nativa llena | La pulsación del mando virtual queda fuera de ambos streams. El contador de la cola de captura queda en 0 porque SDL descartó el evento antes del despacho. |
| Ciclo de vida | Sin ventana la captura queda inactiva. Durante la sesión se admite una única captura. Tras cerrar o liberar, el handler ordinario sigue su propio ciclo y una captura liberada deja de recibir eventos. |
| Trazas | El fixture imprime JSON de botones y ejes con marca de tiempo, instancia, canal y valor. Deserializa y reinyecta los eventos en SDL y compara lo recibido por el mismo prefijo. |

La integración usa la DLL nativa y los métodos reales de bombeo, consumo y despacho del framework, desde sus ventanas SDL de escritorio sin renderizar. Las inyecciones de prueba usan SDL y la misma ruta que la captura productiva. El entorno de validación fue Windows. Quedan por validar los controladores físicos, macOS y Linux, la identidad persistente en equipos reales y la distribución instalada del cliente.

```powershell
# $osuSourcePath apunta a una copia de compilación del tag oficial indicado arriba.
$filter = 'FullyQualifiedName~BmsControllerSdlCaptureTest|FullyQualifiedName~BmsKeyBindingConfigurationTest|FullyQualifiedName~BmsScratchPositionConfigTest|FullyQualifiedName~BmsAutoScratchActionsTest|FullyQualifiedName~BmsFramedReplayInputHandlerTest|FullyQualifiedName~TestSceneBmsAutoScratchInput|FullyQualifiedName~TestSceneBmsBeatorajaScratchInput|FullyQualifiedName~TestSceneBmsBeatorajaHcnKeyboardInput|FullyQualifiedName~TestSceneBmsScratchPositionGameplay'
dotnet test osu.Game.Rulesets.BmsRuleset.Tests/osu.Game.Rulesets.BmsRuleset.Tests.csproj -c Debug "-p:OsuSourcePath=$osuSourcePath" --filter $filter --logger 'console;verbosity=normal'
```

Resultado Debug en .NET SDK 10.0.401. **111 aprobadas, 0 fallidas y 0 omitidas** entre los 10 casos SDL y las 101 regresiones del baseline. Las advertencias preexistentes de compilación coinciden con P0. Tras añadir la comprobación explícita de eventos Joystick y Gamepad simultáneos en SDL2, se reejecutaron los 10 casos SDL y pasaron los 10.

## Delta

- [BmsControllerCapture.cs](../../osu.Game.Rulesets.BmsRuleset/IO/Input/BmsControllerCapture.cs), `+261/-0` productivas. Incorpora la adquisición, el inventario y el registro compartidos por SDL2 y SDL3. Reutiliza los bindings SDL transitivos del framework, Harmony empaquetado y `BmsLogger`.
- [BmsControllerSdlCaptureTest.cs](../../osu.Game.Rulesets.BmsRuleset.Tests/Normal/Gameplay/Input/BmsControllerSdlCaptureTest.cs), `+479/-0` de pruebas. Reutiliza NUnit, las ventanas y `JoystickHandler` del framework.
- Este documento es la única adición de documentación. El delta de P1 consta de estos tres archivos y deja la activación jugable, el procesamiento y la configuración para sus fases correspondientes.
