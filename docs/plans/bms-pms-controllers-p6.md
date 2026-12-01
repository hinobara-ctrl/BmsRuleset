# P6 — Auditoría y entrega de controladores BMS/PMS

Baseline `743e9cc923516aaf01687aa6f26e6542c9eaa0a2`. Base de P6 `79e817abd5b672e239a1ed76c3911d1aff8c7244`. Windows x64, SDK .NET 10.0.401, osu!lazer `2026.1115.0-lazer` (`169c0208248cf562a7c75a7a431e51c0e3dac0a1)) y osu!framework `2026.1114.0` (`ff1ae763ae01a0e8b0efb2fc32f7b9f7c283c800`). [Paquete oficial](https://github.com/ppy/osu/releases/tag/2026.1115.0-lazer)

## Calibración desde posiciones absolutas

Las pruebas SDL virtuales armaron el aislamiento desde cero y lo rechazaron con posiciones positivas, negativas, próximas al límite de 16 bits y una rejilla impar que nunca representa cero. Con el período conocido, la captura raw midió 65.536 unidades en una vuelta de ocho pasos desde tres posiciones impares distintas. La observación sin filtro siguió enviando los movimientos al handler convencional. Con dos gamepads idénticos, el cero de uno liberó en el estado convencional la dirección que el otro mantenía físicamente en 25.000. El handler recibe el canal y el valor una vez eliminado el ID de instancia. Reconciliar ese estado compartido de forma general requeriría registrar las contribuciones de otros mandos o intervenir en el handler. [Estado de los ejes en osu!framework](https://github.com/ppy/osu-framework/blob/ff1ae763ae01a0e8b0efb2fc32f7b9f7c283c800/osu.Framework/Input/StateChanges/JoystickAxisInput.cs)

beatoraja inicializa cada algoritmo con la posición actual de su eje. OpenLR2 conserva la posición por mando y distingue los ejes circulares de los centrados. Ambos controlan su estado convencional por dispositivo. BmsRuleset conservó el aislamiento de P5 y añadió la alternativa autorizada para introducir un período conocido y unidades SDL verificadas por vuelta física. Un clic en Scratch asigna el eje calibrado del perfil. Cuando el dispositivo está disponible, el prefijo permite consultar sus claves convencionales sin armar la supresión. Los tests comprobaron el guardado con el eje fuera de cero y la ausencia de entradas convencionales provocadas por la asignación. [beatoraja, commit estudiado](https://github.com/exch-bms2/beatoraja/blob/cdd5ffaaef52ca228b01f1b7af2adbf7c4a4a66a/src/bms/player/beatoraja/input/controller/BMControllerInputProcessor.java) · [OpenLR2, cambios de entrada](https://github.com/GOMazk/OpenLR2/pull/316/files)

La detección automática exige el paso observado entre ambos extremos consecutivos del rango firmado de 16 bits. Una rejilla que omite un extremo necesita el período conocido. Con el período disponible, las trazas independientes verificaron desplazamientos netos de una vuelta, media vuelta, dos vueltas y un giro con retroceso. Las muestras miden desplazamiento, por lo que la instrucción de girar exactamente una vuelta física aporta una referencia que el programa no puede inferir de la señal. Un salto exacto de medio período es ambiguo y rechaza la calibración. Un salto más grande puede confundirse con movimiento en sentido contrario. Si se desborda la cola propia, el monitor cancela la operación y conserva la calibración previa.

El monitor presenta los valores raw de ejes sin calibración. Un eje calibrado utiliza el paso circular y la inversión de su disco. Cambiar de eje, disco o dispositivo reinicia su referencia. Los perfiles con el mismo nombre muestran un sufijo basado en el ID persistente. Si dos prefijos coinciden, la etiqueta incluye el ID completo.

## Auditoría de código

| Área revisada | Cambio aplicado o decisión |
| --- | --- |
| Captura SDL y asignación | La primera medición detectó 24 bytes adicionales por evento. Se trasladó el predicado que capturaba el ID a la ruta de desconexión/remapeo. La consulta de alias para un eje conocido comparte la preparación y el lock nativo del filtro de asignación. El prefijo sigue acotado a `HandleEvent`. |
| Gameplay, entrada y replay | Se reutiliza el registro de identidades en el monitor y el gameplay. El estado de las acciones convencionales sólo se consulta para el puente cuando existe una sesión o una acción de controlador. Se conservó el siguiente instante representable tras el checkpoint y se comprobó después de archivar y reabrir el replay. El motor de juicios y el formato se mantienen como en P4. |
| Perfiles | El registro resuelve instancias sin dejar al monitor apuntando al mando anterior. La selección física distingue dispositivos incluso con el mismo nombre. Período, unidades y deadzone permanecen en el disco y modo de firmware. La migración de Realm de P4 se conservó. |
| Ajustes y panel | Se reutilizó el cálculo circular. Cambiar de disco, eje, tipo de scratch o período cancela una calibración activa. Al desechar el panel se liberan suscripciones sin encolar otro render. Las filas reusan los botones nativos y presentan la acción y su limpieza en la misma fila. Las capturas con todos los controles asignados permiten revisar el resultado. |
| Cambios descartados | Se conservó el encabezado de `SettingsSubsection`. El estilo con interruptor de Joystick pertenece a un tipo privado que controla el estado de un handler real. Crear otro handler o reflejar ese tipo aumentaría el acoplamiento. Tampoco se añadieron reconciliación convencional global, autodetección universal de vueltas, parches del framework ni un segundo almacén. |

## Instalación y configuración

1. En osu!lazer `2026.1115.0-lazer`, abre **Settings → General → Open osu! folder**. Cierra el cliente, guarda una copia de la DLL BMS anterior si existe y coloca la DLL Release en `rulesets` dentro de esa carpeta. Reinicia el cliente y selecciona **BMS**.
2. En **Settings → Input**, pulsa el encabezado **Device: BMS / PMS Controller** para activar el soporte. Conecta el mando y abre **Monitor inputs**. Selecciona el dispositivo y crea o recupera su perfil BMS o PMS. Ante dos unidades ambiguas, elige el perfil por su sufijo y usa **Identify by pressing a button**.
3. Para cada disco BMS, selecciona **Analog** o **Digital** en **Scratch type**. Para un disco analógico, elige el eje. Si el eje puede comenzar en cero, sigue la calibración guiada y gira despacio una vuelta física. Si el modo tiene un rango o reposo distinto, introduce el período circular y las unidades SDL por vuelta comprobadas para ese firmware. El número de pasos físicos del encoder puede diferir de las unidades SDL. Puedes compartir el disco calibrado entre 7K y 7K (2P) y calibrar cada lado de DP por separado.
4. En **Settings → Input → Shortcuts and gameplay bindings → Configure… → BMS → Controller**, elige el perfil para la variante. Para asociar el eje analógico a ambas direcciones, pulsa **Scratch** o **Reverse Scratch**. Calibra el disco antes de jugar. Para un disco digital, pulsa el botón que quieres asignar. En DP elige los dos lados. Keyboard conserva los controles convencionales.

## Rendimiento y ciclo de vida

Medición Release con SDL3 `3.5.0-ea7a2da`. El arnés encoló 96 ráfagas por pasada y midió en el mismo hilo el despacho del framework más el drenaje de la cola BMS. El control inactivo usó la misma ventana y el mismo handler sin instalar el prefijo de captura. La tabla muestra los rangos de las dos mediciones por estado. La latencia p95 corresponde al intervalo de software desde el comienzo de la inserción de la ráfaga hasta el drenaje.

| Traza | Eventos por pasada | Mediana apagado / activo (ns por evento) | p95 apagado / activo (μs) | Profundidad máxima activa |
| --- | ---: | --- | --- | ---: |
| SP | 1.440 | 100,0–120,0 / 160,0–213,3 | 5–7 / 7–8 | 15 |
| DP | 2.880 | 56,7–83,3 / 70,0 | 11–12 / 8–9 | 30 |
| PMS DP | 3.456 | 36,1–50,0 / 105,6–108,3 | 5–6 / 8 | 36 |

El arnés registró 56 bytes por evento en los dos estados y conservó el mismo número de entradas convencionales. Las ráfagas ordinarias se drenaron completas. La prueba de saturación forzó 4.100 muestras con una capacidad de 4.096. La configuración conservó el valor guardado y permitió abrir el monitor de nuevo. El registro de dispositivos se consulta al iniciar, ante cambios de conexión o discontinuidad. El camino estable sólo actualiza el límite de despacho bajo el lock SDL y la cola bajo su lock.

En tres ciclos del monitor con los ajustes nativos, el número de suscripciones de captura a `Window.Update` volvió a cero en cada cierre. La prueba de dos discos DP terminó la sesión de gameplay, comprobó la retirada de esa suscripción y verificó mediante referencia débil que el objeto de sesión se pudo recolectar. Las pruebas de cancelación, foco, desconexión y reapertura recorrieron la misma protección de liberaciones pendientes de P5.

El corte anterior del control remoto quedó registrado como una interrupción de la herramienta. En el log aislado apareció el diálogo de salida, seguido de `Stopping` y `Stopped`, y el proceso de esa copia ya había terminado. La DLL final repitió las dos aperturas de menú, inició el mapa de validación, respondió a la acción convencional de velocidad y cerró por el diálogo normal. En ninguna comprobación se terminó ni se modificó la instancia personal.

## Pruebas y comparación

| Ejecución filtrada | Aprobadas | Fallidas | Omitidas | Total |
| --- | ---: | ---: | ---: | ---: |
| Baseline original, general Debug | 4.823 | 3 | 3 | 4.829 |
| P6, general Debug antes del ajuste compacto de las filas | 4.951 | 3 | 3 | 4.957 |
| P6 definitivo, regresiones Release | 265 | 0 | 0 | 265 |

La comparación alineó cada caso con su método y nombre. Para los tres fixtures de mods aleatorios agrupó por método y cantidad de resultados, porque NUnit generó semillas distintas en cada ejecución. Los grupos del baseline conservaron sus resultados y P6 añadió 128 ejecuciones aprobadas. El filtro Release sobre el código definitivo incluye las filas compactas, la ruta SDL, calibración, configuración, replays, teclas, keysounds y gameplay. Se excluyeron los benchmarks optativos. Dos omisiones prueban un backend FFmpeg ausente y el binario lo incluye. `CompareLocalReplays` requiere un corpus local indicado en `BMS_REPLAY_CORPUS`. Los replays sintéticos sí se verificaron.

| Nombre completo | Baseline | Rama | Causa y mensaje reproducido |
| --- | --- | --- | --- |
| `osu.Game.Rulesets.BmsRuleset.Tests.Normal.Localisation.BmsLocalisationTest.TestResourceKeysAndFormatArgumentsMatch` | Falló | Falló | Existe `mod_extra_mode` en el recurso inglés y falta en el chino. Ambos resultados indican `Missing (1): < "mod_extra_mode" >`. |
| `osu.Game.Rulesets.BmsRuleset.Tests.Normal.Result.Statistic.BmsGaugeHistoryGraphTest.TestAutoGaugeGraphCyclesFromFinalGaugeAndWrapsWithEachGaugeResult` | Falló | Falló | La salud del gráfico pasa por `float`. La comparación exacta espera `0.7` y recibe `0.69999998807907104`. |
| `osu.Game.Rulesets.BmsRuleset.Tests.Visualize.TestSceneBmsResultScreenStatistics.TestAutoGaugeHistory` | Falló | Falló | Con un gauge seleccionado, el gráfico dibuja esa serie y conserva la leyenda. La escena espera cinco rutas. El primer nombre esperado es `Easy gauge history` y el obtenido es `Hard gauge history`. |

La evidencia anterior de sensibilidad incluye la mutación de liberación compartida de P4 y la retirada temporal del consumo de liberaciones en P5. Aquí se conservan además el diagnóstico reproducible del estado de eje compartido, las expectativas literales para viajes de calibración, la cancelación por pérdida y la comprobación de retención tras gameplay.

## Delta y artefactos

P6 suma `+246/−119` líneas C# productivas, `+10/−2` de recursos y `+348/−7` de pruebas sobre P5. El total sobre el baseline es `+2658/−7` C# productivas, `+106` de recursos, `+2887` de pruebas y `+276` del script de investigación, además de los informes. El manifiesto local registra el SHA del commit publicado, el SHA-256 de la DLL oficial verificada y el recuento de documentación.

Los archivos `p6-device.png`, `p6-bindings.png` y `p6-official-*.png` proceden del cliente oficial aislado. En `configured-virtual`, `keyboard-7k.png` contrasta con `controller-7k.png`. Los demás registros muestran 7K (2P), DP 7K en dos tramos, PMS 9K, dos discos calibrados, scratch digital y el desplegable de perfiles idénticos. Las capturas del arnés se tomaron con la misma DLL Release instalada en el cliente oficial.

## Compatibilidad y límites

| Entorno o señal | Evidencia |
| --- | --- |
| Windows, SDL3 Gamepad y joystick raw | Captura y despacho nativo con dispositivos virtuales, incluido un par idéntico, desconexión, reconexión y pérdida de cola. |
| Windows, SDL2 Gamepad y joystick | Rutas SDL nativas virtuales, valores raw, tiempo de 32 bits con desbordamiento y liberaciones de asignación. |
| SP, DP, PMS 9K y DP 9K | Acciones virtuales hasta gameplay, secuencias de dos discos, 9 y 18 teclas, prioridad de alias y replays comparados. |
| Cliente oficial Windows | Ejecutable objetivo con biblioteca aislada, menús del cliente y mapa BMS de prueba. Las capturas de perfiles completos proceden de un arnés renderizado con SDL virtual y los mismos componentes de lazer. |
| Hardware físico, macOS y Linux | Pendientes de validación. No hay certificación por fabricante o firmware. Hat queda sin soporte específico. |

`DroppedCaptureEvents` mide descartes posteriores al despacho, dentro de la cola BMS. SDL puede rechazar entradas antes del despacho. Las mediciones de software excluyen la latencia del hardware y del USB.
