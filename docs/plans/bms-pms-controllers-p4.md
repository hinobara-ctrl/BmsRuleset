# P4 — Perfiles físicos y controladores en gameplay

Base aprobada: **59dec95f1d91b53ca986fff72ec274417cb7e79d**. Pruebas en Windows con .NET 10.0.401, osu!lazer **2026.1115.0-lazer** (`169c0208248cf562a7c75a7a431e51c0e3dac0a1`) y osu!framework **2026.1114.0** (`ff1ae763ae01a0e8b0efb2fc32f7b9f7c283c800`).

## Persistencia

La misma base Realm guarda los perfiles BMS/PMS. El nuevo valor de configuración registra identificadores independientes para el controlador físico, sus modos de firmware y las composiciones por variante. Un disco calibrado pertenece a un modo del controlador y puede asignarse a varias variantes. Las pruebas guardan dos configuraciones 7K, una configuración PMS, dos discos DP de un solo controlador y dos modos del mismo controlador. Al reabrir Realm, restaurar las asignaciones de un perfil conserva las del otro y los dos discos.

La migración lee el valor V1 completo antes de guardar el V2 y conserva los datos originales. Una identidad legacy inequívoca se comparte entre variantes. Si sólo consta el modelo o hay slots legacy indistinguibles, se retienen identificadores separados. El reconocimiento utiliza el modelo, el serial, la ruta cuando SDL la expone y el número de ejes y botones cuando está disponible. La prueba con un mismo modelo y serial distingue dos capacidades de firmware incompatibles. El ID de instancia interviene en el despacho y la asociación de la conexión actual. [Registro de dispositivos de beatoraja](https://github.com/exch-bms2/beatoraja/blob/cdd5ffaaef52ca228b01f1b7af2adbf7c4a4a66a/src/bms/player/beatoraja/input/controller/SdlDeviceRegistry.java)

## Entrega y tiempo

La sesión lee los eventos del despacho SDL que ya ejecutó el framework. Usa las acciones, filtros, reloj, ajustes de velocidad y grabador de BMS. Varios botones y las asignaciones convencionales pueden mantener la misma acción. La liberación de una fuente respeta las otras que siguen activas. Al armar un disco, el marcador de baseline precede al primer movimiento que se interpreta. Cada disco tiene su propio procesador y vencimiento. La cola BMS perdida invalida las fuentes que podrían haber quedado retenidas. `DroppedCaptureEvents` mide los descartes en esa cola. SDL puede descartar entradas antes del despacho.

El grabador y el playfield reciben la misma hora efectiva de la acción. El puente convierte el tiempo SDL al reloj del gameplay con la tasa de ese reloj. Conserva transiciones pendientes en orden, incluso cuando comparten instante. Para una entrada tardía, el límite inferior es el primer valor representable tras el último instante ya consolidado. El siguiente valor representable evita repetir un evento automático en el lado equivocado del checkpoint. El diagnóstico de sesión conserva el número de ajustes, el mayor ajuste y los tiempos y la causa del ajuste más reciente. El motor de juicios, las ventanas, la puntuación y el archivo de replay conservan su implementación. [Checkpoint e instante de entrada en beatoraja](https://github.com/exch-bms2/beatoraja/blob/cdd5ffaaef52ca228b01f1b7af2adbf7c4a4a66a/src/bms/player/beatoraja/play/AbstractJudgeManager.java#L259)

| Escena | Observación |
| --- | --- |
| Control sin puente, despacho a 3040 ms | Las marcas 3000 / 3010 / 3030 / 3035 llegaron al grabador como 3040 / 3040 / 3040 / 3040. Ambos juicios usaron 3040. |
| Puente con las cuatro entradas pendientes | El grabador conservó 3000 / 3010 / 3030 / 3035. Los juicios usaron 3000 y 3030. Cero ajustes. |
| Pulsación tardía y mina ya resuelta a 3005 ms | Igualar la pulsación a 3005 produjo un juicio de mina adicional al reproducir. Usar 3005,0000000000005 conservó los dos juicios y el historial de gauges. Un ajuste de aproximadamente 5 ms por checkpoint consolidado. |
| DP nativo virtual con reloj controlado a 1× | Dos ejes y un botón produjeron las seis transiciones esperadas a intervalos relativos 0 / 10 / 60 / 65 / 66 / 70 ms. La primera llegó con el frame fijado a 2900 ms y el grabador recibió 2818,491 ms en la ejecución registrada. |
| DP nativo virtual con reloj controlado a 1,5× | Los intervalos relativos fueron 0 / 15 / 90 / 97,5 / 99 / 105 ms. La primera marca registrada fue 2780,28905 ms. El retraso del fixture se introdujo para entregar toda la ráfaga en una actualización. |
| LN, CN y HCN | Los extremos usaron 3000 y 3600 ms con pasos de reloj de 8, 33 y 60 ms, respectivamente. Los resultados fueron `Perfect`. El replay archivado reconstruyó los mismos juicios y gauges. CN y HCN incluyeron inversión simultánea de las acciones de scratch. |
| Joystick virtual sin mapeo de gamepad | El playfield recibió scratch analógico y entradas digitales. En PMS recibió 9 y 18 acciones sin calibración. El ensayo de teclas y pad cubrió ambos órdenes, botones del mismo mando, cambios de perfil, desconexión, reconexión, desactivación y pérdida de elegibilidad. El ajuste de velocidad reprodujo el paso del teclado, con un solo paso mientras el botón permanecía pulsado. |

## Validación y alcance

El filtro de P4 cubrió **235 aprobadas, 0 fallidas y 0 omitidas**. Incluye las regresiones seleccionadas P1–P3, pausa, replays, keysounds, las escenas con reloj controlado y la integración con SDL y mandos virtuales. Al quitar temporalmente la protección de liberación compartida, la escena nativa falló cuando soltar el teclado eliminó la acción aún sostenida por el pad. La prueba volvió a pasar con el archivo restaurado. Los registros `.trx` se guardaron fuera del repositorio.

Los 25 casos equivalentes de teclado, replays y keysounds del baseline original (743e9cc923516aaf01687aa6f26e6542c9eaa0a2) aprobaron tanto en el baseline como en P4. La comparación alinea los nombres y resultados de los dos registros.

Las comprobaciones de tiempos del teclado convencional usan la hora de recepción que ofrece el framework. Las trazas virtuales tienen tiempos controlados en Windows. El cliente oficial instalado y la latencia física, los controladores reales, macOS y Linux quedan para validaciones separadas. En SDL2 se conserva la conversión del timestamp de 32 bits y la prueba de desbordamiento de P3.

El delta sobre P3 comprende **+568/−45 líneas productivas** y **+676/−18 de pruebas**, además de este informe. El total orientativo se superó al incorporar en la misma fase la migración por dispositivo y firmware, el enrutamiento jugable con liberación por fuente y el puente temporal compartido con replays. La ampliación reutiliza el almacén, la captura y el procesador existentes. La rama de entrega es `feat/native-bms-pms-controllers`. El SHA de publicación se comunica con la verificación remota.
