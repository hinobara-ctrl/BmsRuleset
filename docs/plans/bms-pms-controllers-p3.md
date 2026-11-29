# P3 Scratch analógico y frontera SDL

**P3 · PASS.** La activación nominal es de 7,5° al 50 % de deadzone. La inversión usa la mitad del umbral angular y el reposo vence tras 60 ms sin avance confirmado. Son parámetros de diseño respaldados por trazas sintéticas. La validación física queda pendiente.

Base [`fe82b460dfaee12ebeeadab6c5a14d76d0b998fd`](https://github.com/hinobara-ctrl/BmsRuleset/commit/fe82b460dfaee12ebeeadab6c5a14d76d0b998fd). Se reutilizan la captura y las referencias de [P1](bms-pms-controllers-p1.md), incluidos osu!lazer `169c0208248cf562a7c75a7a431e51c0e3dac0a1`, osu!framework `ff1ae763ae01a0e8b0efb2fc32f7b9f7c283c800` y beatoraja `cdd5ffaaef52ca228b01f1b7af2adbf7c4a4a66a`. El SHA exacto de entrega se registra al verificar la publicación.

## Referencias

- El banco compila y ejecuta los métodos Java V1 y V2 de beatoraja desde el checkout fijado. V1 activa con el primer movimiento y puede invertir de inmediato. V2 suma dos ticks de diferencia normalizada y vuelve a acumular tras invertir. `analogScratchThreshold` cuenta invocaciones. Con dos llamadas por sondeo, una por dirección, la misma traza inicial liberó a 66/116 ms en V1/V2 con sondeo de 1 ms y a 118/218 ms con sondeo de 2 ms. El banco aísla el algoritmo de los filtros de botones y del juicio. [Código de beatoraja](https://github.com/exch-bms2/beatoraja/blob/cdd5ffaaef52ca228b01f1b7af2adbf7c4a4a66a/src/bms/player/beatoraja/input/controller/BMControllerInputProcessor.java#L498)
- LR2 original recibe scratch digital. En el modo LR2 de IIDXOLLER, el firmware convierte el giro en una salida discreta. Un adaptador puede cumplir esa función con otro mando. La entrada que ya llega como pulsación o liberación usa la ruta digital de P2. El procesador de P3 consume posiciones de ejes analógicos. [Guía comunitaria](https://iidx.org/cons_recommend#lr2-lunaticrave2-compatibility) · [Modo LR2 de GAMO2](https://support.gamo2.com/en/djdao/redlms/iidxoller-options/#463-lr2-mode)
- El manual de IIDXOLLER recomienda 6° de activación y 4° de inversión para su firmware. El menor recorrido de inversión aporta evidencia a favor de umbrales distintos. La FAQ de GAMO2 obtiene la referencia nominal arcade de 7,5° de 3 pasos de 144. Los valores se usan como referencias de fabricante y de diseño. La respuesta depende también de qué muestras entrega el firmware. [Ajustes B7 y B8 de IIDXOLLER](https://support.gamo2.com/en/djdao/redlms/iidxoller-options/#432-global---turntable-settings) · [FAQ de PHOENIXWAN](https://www.gamo2.com/en/product/PHOENIXWAN-Entry-Model/faq.html)
- La guía comunitaria de IIDX indica que en determinadas colas Back-Spin Scratch una ausencia breve de entrada, en el momento adecuado, puede dar PGREAT. Es una observación sobre el juicio de IIDX. En la prueba del motor BMS, soltar en la cola resolvió LN como `Perfect`. CN y HCN requirieron la pulsación opuesta, que se produjo con la liberación anterior en la misma marca. La salida de P3 consiste en esos flancos de entrada. [Guía de Back-Spin Scratch](https://iidx.org/beginner/cn#back-spin-scratch-bss)

## Comparación de la cuantización

El script aplica los cuatro pares a dos tramos monótonos de doce pasos, uno por dirección, con un paso reportado cada 5 ms. La tabla muestra los pasos mínimos de activación e inversión que produjeron las transiciones. Todos los pares usan 60 ms de inactividad en esta comparación.

| Unidades por vuelta física | 7,5° / 3,75° | 7,5° / 5° | 6° / 4° | 7,5° / 7,5° |
| ---: | ---: | ---: | ---: | ---: |
| 72 | 2 / 1 | 2 / 1 | 2 / 1 | 2 / 2 |
| 144 | 3 / 2 | 3 / 2 | 3 / 2 | 3 / 3 |
| 200 | 5 / 3 | 5 / 3 | 4 / 3 | 5 / 5 |
| 288 | 6 / 3 | 6 / 4 | 5 / 4 | 6 / 6 |
| 360 | 8 / 4 | 8 / 5 | 6 / 4 | 8 / 8 |
| 432 | 9 / 5 | 9 / 6 | 8 / 5 | 9 / 9 |

Los tres primeros pares producen los mismos flancos a 72 y 144 unidades en esta traza. A 200 unidades coinciden los dos primeros pares. A 288, los cuatro pares producen secuencias distintas. Allí `6° / 4°` adelanta la activación 5 ms y retrasa la inversión 5 ms respecto de `7,5° / 3,75°`, con la cadencia sintética ensayada.

Con los parámetros aprobados y 144 unidades, el banco conserva una sola pulsación durante rotación continua y cruces de rango. En la traza de inversión deliberada cambia de dirección a 70 ms, frente a 60 con inversión inmediata y 80 con 7,5°. En reposo las oscilaciones de un paso se cancelan, y durante una pulsación regresar al mismo extremo deja vencer el plazo. En la traza lenta de pasos separados por 45 ms, 35 ms impide acumular y 60 ms permite activar. En otra traza, 100 ms une dos giros separados por 75 ms. El banco comprueba las mismas transiciones al agrupar eventos en actualizaciones de 1, 2, 7, 16 y 33 ms.

## Procesador y tiempo

- El período circular y las unidades calibradas por vuelta son independientes. `ActivationDegrees = 7.5 × deadzone / 50` y `ReverseDegrees = ActivationDegrees / 2`. Ambas magnitudes se convierten por separado al mínimo número entero de unidades que alcanza el ángulo. Se acumulan deltas en unidades originales. El 0 % acepta el primer delta distinto de cero que tenga dirección inequívoca.
- En reposo se acumula desplazamiento neto y un hueco de 60 ms cierra el tramo parcial. En movimiento, avance confirmado significa superar el extremo anterior en la dirección activa o completar una inversión. La inversión suelta la dirección anterior y pulsa la opuesta con la marca de esa muestra. Una oscilación que sólo regresa a un extremo conocido no renueva el plazo.
- El llamador entrega las muestras en orden, incluidas las que comparten marca temporal. Todo movimiento válido en la marca exacta del vencimiento se evalúa antes de expirar el plazo. Al avanzar a un instante cuyo conjunto de muestras ya está cerrado, una dirección inactiva durante 60 ms se libera en el vencimiento, incluso si la actualización llega después. Para mantener ese orden, una integración que lea el reloj SDL2 debe excluir de ese corte el milisegundo aún abierto.
- Un salto exacto de medio período suelta sólo el disco afectado y usa esa posición para fijar un origen nuevo. Una discontinuidad explícita hace lo mismo y acepta una referencia conocida o la primera posición disponible. La siguiente muestra inequívoca contribuye al acumulador. Un salto mayor que medio período puede quedar indistinguible de un desplazamiento menor contrario si faltaron muestras.
- En SDL2 el reloj de eventos es de 32 bits en milisegundos. La conversión recupera la marca en el dominio de `SDL_GetTicks64` usando su antigüedad modular y rechaza marcas futuras o fuera de la mitad del rango. SDL3 usa sus marcas en nanosegundos. La traza nativa conserva `0xfffffff0 → 0x00000010 → 0x00000010`, con 32 ms entre las primeras dos muestras y orden de despacho entre las dos iguales. [Reloj SDL2](https://wiki.libsdl.org/SDL2/SDL_GetTicks64) · [Reloj SDL3](https://wiki.libsdl.org/SDL3/SDL_GetTicksNS)

## Estado inicial y recuperación

Los pedidos de referencia se resuelven en `IWindow.Update`, tras el despacho del framework. La captura usa `SDL_LockJoysticks` y comprueba si hay eventos joystick pendientes mediante `SDL_HasEvents`. Cuando la cola está libre de esos eventos se lee la posición actual del handle que ya abrió el host y se añade un marcador ordenado a la cola BMS. El armado se produce en ese marcador. El consumidor toma los eventos posteriores en orden de cola, aunque compartan marca. Si SDL desconoce el estado inicial o falta el handle, un marcador sin posición avisa de usar la primera muestra como origen. [Bloqueo SDL3](https://wiki.libsdl.org/SDL3/SDL_LockJoysticks) · [Bloqueo SDL2](https://wiki.libsdl.org/SDL2/SDL_LockJoysticks) · [Consulta de la cola SDL](https://wiki.libsdl.org/SDL3/SDL_HasEvents)

En ambos SDL, la prueba observó el handle adelantado mientras la cola aún tenía los movimientos. La captura difirió el marcador hasta el despacho y el procesador recibió +207 como primer desplazamiento después del armado. La prueba de desbordamiento descartó el prefijo incompleto, soltó los dos discos de esa cola y rearmó por marcadores con la posición más reciente. El marcador espera espacio sin contar otro descarte. En ruta de juego, P4 consumirá el reinicio por disco o por ámbito de captura según la señal disponible. `DroppedCaptureEvents` sigue midiendo exclusivamente pérdidas en la cola BMS.

## Verificación y delta

```powershell
# Desde el clon de BmsRuleset, con Node, Git y Java.
node ./scripts/compare-scratch.mjs ../referencias/beatoraja > transitions.csv
# Con un runtime Java sin javac, pasar la ruta de ECJ como tercer argumento.
$filter = 'FullyQualifiedName~BmsAnalogScratchProcessorTest|FullyQualifiedName~BmsController|FullyQualifiedName~BmsKeyBindingConfigurationTest|FullyQualifiedName~BmsScratchPositionConfigTest|FullyQualifiedName~BmsAutoScratchActionsTest|FullyQualifiedName~BmsFramedReplayInputHandlerTest|FullyQualifiedName~TestSceneBmsAutoScratchInput|FullyQualifiedName~TestSceneBmsBeatorajaScratchInput|FullyQualifiedName~TestSceneBmsBeatorajaHcnKeyboardInput|FullyQualifiedName~TestSceneBmsScratchPositionGameplay'
dotnet test osu.Game.Rulesets.BmsRuleset.Tests/osu.Game.Rulesets.BmsRuleset.Tests.csproj -c Debug "-p:OsuSourcePath=$osuSourcePath" --filter $filter --logger 'console;verbosity=minimal'
```

`$osuSourcePath` apunta a una copia de compilación del tag oficial `2026.1115.0-lazer`. El script incluye las muestras originales y las expectativas de la comparación. El SHA-256 del CSV regenerado en Windows fue `8d0dacad472486a60eb8904a76fbabf9ae6860952292b2921d57973b2b12b7d`.

**182 aprobadas, 0 fallidas y 0 omitidas** en Debug con .NET SDK 10.0.401. Incluye 136 regresiones y 46 casos de P3. La compilación emitió las dos advertencias preexistentes registradas en P1.

| Archivo | Delta |
| --- | --- |
| [BmsAnalogScratchProcessor.cs](../../osu.Game.Rulesets.BmsRuleset/IO/Input/BmsAnalogScratchProcessor.cs) | +139/-0 productivas. Reutiliza las acciones y el mapeo de scratch existentes. |
| [BmsControllerCapture.cs](../../osu.Game.Rulesets.BmsRuleset/IO/Input/BmsControllerCapture.cs) | +127/-4 productivas. Reutiliza la cola, los handles y el ciclo de ventana SDL. |
| [BmsAnalogScratchProcessorTest.cs](../../osu.Game.Rulesets.BmsRuleset.Tests/Normal/Gameplay/Input/BmsAnalogScratchProcessorTest.cs) | +237/-0 de pruebas independientes. |
| [BmsControllerSdlCaptureTest.cs](../../osu.Game.Rulesets.BmsRuleset.Tests/Normal/Gameplay/Input/BmsControllerSdlCaptureTest.cs) | +202/-1 de pruebas SDL nativas con mandos virtuales. |
| [BmsControllerScratchResearchTest.cs](../../osu.Game.Rulesets.BmsRuleset.Tests/Normal/Gameplay/Judgement/BmsControllerScratchResearchTest.cs) | +91/-0 de pruebas sobre el motor existente. |
| [compare-scratch.mjs](../../scripts/compare-scratch.mjs) | +276/-0 de evidencia reproducible. El CSV se regenera a partir del script. |

La cobertura SDL se ejecutó con mandos virtuales en Windows. La interpretación del firmware en mandos físicos, la validación en macOS y Linux y el cliente oficial instalado quedan pendientes. P4 evaluará además la retención de una acción compartida entre dos botones o entre teclado y mando. P5 deberá resolver el alcance de las acciones auxiliares excluidas de `AllowsAction()`.
