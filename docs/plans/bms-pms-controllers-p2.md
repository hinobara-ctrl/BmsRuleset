# P2 · Perfiles digitales BMS/PMS

**P2 · PASS.** Cada variante puede guardar, cargar y restablecer su perfil de mandos. La fase entrega el registro y la traducción digital para que el juego y la interfaz los consuman en sus fases correspondientes.

Base inmediata [`1e2c98db5ab9668bcf5b949f0f11af0fc2b32ee2`](https://github.com/hinobara-ctrl/BmsRuleset/commit/1e2c98db5ab9668bcf5b949f0f11af0fc2b32ee2). Base original `743e9cc923516aaf01687aa6f26e6542c9eaa0a2`. La evidencia utiliza los mismos pins de [P1](bms-pms-controllers-p1.md), incluidos [osu!lazer 2026.1115.0](https://github.com/ppy/osu/tree/169c0208248cf562a7c75a7a431e51c0e3dac0a1) y [osu!framework 2026.1114.0](https://github.com/ppy/osu-framework/tree/ff1ae763ae01a0e8b0efb2fc32f7b9f7c283c800). El SHA exacto de entrega se registra en el informe de publicación junto con el cotejo del remoto.

## Perfiles y dispositivos

- Se usa `BmsRulesetConfigManager` y su almacén Realm para guardar los perfiles en `ControllerProfilesV1`. La clave de cada perfil es el `BmsLayoutVariant` existente. La lista procede de `BmsKeyBindingConfiguration.AvailableVariants` y las acciones permitidas de `ActionToColumn`. El guardado y restablecimiento operan por variante. Una entrada JSON ilegible se conserva para diagnóstico.
- Cada perfil tiene posiciones lógicas para sus dispositivos. Una posición puede contener ambos lados de DP, o ambos lados pueden usar posiciones distintas. La clave digital combina la posición y el número de botón SDL. El traductor conserva el orden de las transiciones que recibe, con `BmsAction` y estado pulsado o liberado.
- La reconexión reserva primero las coincidencias con evidencia más específica. La serie identifica la unidad aunque cambie de puerto. Una ruta guardada representa un puerto cuya estabilidad debe conocer el consumidor. El modelo por sí solo permite asignar una instancia si el emparejamiento es único entre los dispositivos y las posiciones pendientes. La llegada de un solo mando para dos posiciones anónimas sigue siendo ambigua.
- La identificación manual acepta una pulsación de un candidato sin asignar para la posición. Si en ese momento aparece una serie única, el perfil puede guardarla para la siguiente reconexión. Dos modelos idénticos sin metadatos diferenciables se distinguen por instancia mientras están conectados.

## Revisión de P1

| Observación | Decisión |
| --- | --- |
| Pérdidas | `DroppedCaptureEvents` cuenta desbordamientos de la cola BMS. SDL puede perder un evento antes del despacho aun cuando ese contador marque cero. En P4 se evaluará cómo liberar acciones ante una discontinuidad comprobada o una desconexión y cómo resincronizar el estado. |
| Estado inicial | `SnapshotDevices` entrega metadatos. P3 y P4 deben probar la lectura de posición y botones desde los handles que ya abrió SDL al activar, cambiar de perfil o reconectar. La muestra inicial debe fijar la referencia y delimitar qué eventos posteriores aún deben aplicarse. En P3 se verificará la ausencia de scratches falsos y la conservación del primer movimiento legítimo. |
| Contención | La inicialización protege la detección de backend, verificación de firma e instalación. Una excepción en el prefijo o el inventario detiene la sesión de captura, la marca como fallida y deja que el cliente siga despachando. El cierre normal libera el prefijo. Se indujo un fallo en la resolución de un alta SDL2 y se comprobó la entrega normal del botón y el reinicio de la captura. |
| HID genérico | Se probó un joystick SDL3 sin mapeo Gamepad mediante la ruta productiva. Entregó el valor raw del eje y las transiciones de 9 y 18 botones. El soporte Hat queda sujeto a trazas de hardware que lo justifiquen. |
| Reloj SDL2 | El contador nativo de 32 bits en milisegundos desborda tras aproximadamente 49,7 días. P3 debe cubrir el cruce de `0xfffffff0` a `0x00000010`, con 32 ms transcurridos, en sus pruebas temporales de movimiento y detención. |

## Verificación

| Evidencia | Resultado |
| --- | --- |
| Modelo digital | Ocho variantes, registros inválidos rechazados, pulsación y liberación de scratch en 7K (2P) con acciones SP, acordes de nueve y dieciocho botones, DP con uno o dos dispositivos y reconexión por serie o ruta. Se comprobó desambiguación por pulsación y restauración de la asignación con otro ID SDL. |
| Persistencia Realm | Dos perfiles independientes sobrevivieron la reapertura de la base de datos. Restablecer uno dejó el otro disponible. Los registros preexistentes de teclado y mando convencional conservaron sus IDs, ámbito, acción y combinación. |
| Integración SDL en Windows | Los dispositivos virtuales pasaron por el prefijo productivo de P1. Los perfiles 9K y DP 9K procesaron pulsaciones y liberaciones de un joystick genérico. El fallo simulado de la captura SDL2 dejó operativo el handler ordinario. |
| Regresión | 101 pruebas filtradas de configuración, input, scratch, filtros y replays. |

```powershell
# $osuSourcePath apunta a una copia de compilación del tag oficial indicado arriba.
$filter = 'FullyQualifiedName~BmsController|FullyQualifiedName~BmsKeyBindingConfigurationTest|FullyQualifiedName~BmsScratchPositionConfigTest|FullyQualifiedName~BmsAutoScratchActionsTest|FullyQualifiedName~BmsFramedReplayInputHandlerTest|FullyQualifiedName~TestSceneBmsAutoScratchInput|FullyQualifiedName~TestSceneBmsBeatorajaScratchInput|FullyQualifiedName~TestSceneBmsBeatorajaHcnKeyboardInput|FullyQualifiedName~TestSceneBmsScratchPositionGameplay'
dotnet test osu.Game.Rulesets.BmsRuleset.Tests/osu.Game.Rulesets.BmsRuleset.Tests.csproj -c Debug "-p:OsuSourcePath=$osuSourcePath" --filter $filter --logger 'console;verbosity=minimal'
```

**132 aprobadas, 0 fallidas y 0 omitidas** en Debug con .NET SDK 10.0.401. Se ejecutaron 18 casos de perfiles y persistencia, 13 de integración SDL y 101 regresiones del baseline. La compilación emitió las mismas dos advertencias preexistentes de P1.

## Delta

| Archivo | Adiciones y eliminaciones |
| --- | --- |
| [BmsControllerBindings.cs](../../osu.Game.Rulesets.BmsRuleset/IO/Input/BmsControllerBindings.cs) | +147/-0 productivas. Modelo de perfil, asignación por instancia y traducción digital. |
| [BmsRulesetConfigManager.cs](../../osu.Game.Rulesets.BmsRuleset/Gameplay/Configuration/BmsRulesetConfigManager.cs) | +55/-0 productivas. Reutiliza la configuración Realm del ruleset. |
| [BmsControllerCapture.cs](../../osu.Game.Rulesets.BmsRuleset/IO/Input/BmsControllerCapture.cs) | +98/-55 productivas. Contención de excepciones y contador de la cola BMS en la ruta de P1. |
| [BmsControllerBindingsTest.cs](../../osu.Game.Rulesets.BmsRuleset.Tests/Normal/Gameplay/Input/BmsControllerBindingsTest.cs) | +287/-0 de pruebas de perfiles, reconexión y persistencia. |
| [BmsControllerSdlCaptureTest.cs](../../osu.Game.Rulesets.BmsRuleset.Tests/Normal/Gameplay/Input/BmsControllerSdlCaptureTest.cs) | +72/-8 de pruebas. Reutiliza SDL nativo, el dispatcher real y el handler convencional. |
| Este documento | +52/-0 de documentación técnica. |

El delta queda limitado a estos archivos. La validación física de cada firmware y los resultados en macOS, Linux y el cliente oficial instalado quedan pendientes.
