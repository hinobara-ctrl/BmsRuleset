# P5 — Configuración nativa de controladores BMS y PMS

Base de la fase: `535770ac420fb41c78132250093fe78ed94a4911`. Validación en Windows con osu!lazer `2026.1115.0-lazer` y osu!framework `2026.1114.0`.

## Configuración

- `Settings → Input → Device: BMS / PMS Controller` contiene la activación, el monitor, la selección de perfiles físicos y las propiedades de cada disco. El soporte arranca desactivado. La calibración intenta determinar el período cuando observa ambos extremos de un eje SDL de 16 bits durante una vuelta. Para otros rangos puede utilizarse un período conocido. Si los datos no permiten calcular el recorrido, se informa que la calibración no está disponible.
- `Settings → Input → Shortcuts and gameplay bindings → Configure… → BMS` contiene los grupos desplegables Keyboard y Controller. Keyboard conserva las filas originales del cliente. Controller utiliza las ocho variantes existentes, los perfiles persistentes, las composiciones DP y las acciones auxiliares de velocidad. El botón de restauración se aplica a la selección y la variante del grupo.
- La configuración convencional de Realm se consulta para informar conflictos. Los cambios del grupo Controller se guardan en los perfiles introducidos en P4.

## Aislamiento y cierre

El prefijo SDL conserva los eventos raw para el configurador y reconoce los alias Joystick y Gamepad del control involucrado. La selección utiliza la instancia SDL conectada. Una liberación previamente entregada al cliente sigue su curso durante la asignación. Al abandonar una asignación, cada representación de una pulsación efectivamente suprimida conserva su liberación pendiente hasta que llega esa liberación o se invalida la instancia. El panel se cierra inmediatamente. Ante una discontinuidad en la cola propia o un fallo de captura, el panel detiene la operación.

Con dos mandos virtuales idénticos, se reprodujo el caso en que la liberación de una pulsación suprimida borra en el cliente un botón que el segundo mando sigue sosteniendo. La prueba mutada quitó sólo el consumo de la liberación pendiente. Fallaron las tres rutas comprobadas (SDL3 Gamepad, SDL3 Joystick sin mapa y SDL2 Gamepad). Los casos aprobaron después de restaurar el filtro. Se cubrieron también varias pulsaciones pendientes, reapertura inmediata, pérdida de foco, desconexión y reconexión.

El equivalente analógico se reprodujo con dos ejes SDL3: el retorno a cero de una muestra aislada borraba la dirección convencional del otro mando. Se consume ese retorno exacto si completa la muestra aislada. Una muestra no nula nueva tras cerrar finaliza esa protección y sigue su curso. Para armar una calibración, el canal y sus alias deben estar en cero y el mapeo debe identificar el control de forma inequívoca. Si hay eventos nativos previos pendientes o un mapeo que mezcla controles y no se puede aislar, el panel informa que la operación no está disponible.

## Evidencia

La escena del panel nativo verificó expansión, búsqueda, variantes, asignación de un mando con otro operativo, cierre y restauración independiente. La escena de dispositivo calibró un disco virtual DP y comprobó que el otro conservó sus valores y que PMS ocultó las opciones de scratch. La prueba de replay serializó y reabrió un replay con el checkpoint igual al tiempo actual del gameplay y comprobó la igualdad exacta del siguiente instante representable, además de los juicios y gauges.

Se abrió la DLL Release en una copia aislada del paquete oficial de Windows. Las capturas `p5-device.png`, `p5-keyboard.png`, `p5-bindings.png` y `p5-bindings-dp.png` muestran las dos ubicaciones en el cliente. Los mandos virtuales se probaron con la ruta productiva en el arnés SDL y en la escena de ajustes. La detección física, la latencia de hardware y el comportamiento en macOS y Linux requieren evidencia adicional.

La ejecución filtrada registró 248 casos aprobados, sin omisiones, en `p5-regressions-final.trx`. La mutación se conserva en `p5-muted-release-mutation.trx`. Los registros y las capturas se guardan fuera del repositorio.

El delta comprende **+1286/−53 líneas productivas C#**, **+98 líneas de recursos de localización** y **+492/−6 de pruebas**, además de este informe. La ampliación sobre el presupuesto orientativo se concentra en las dos ubicaciones nativas, los controles de perfiles y calibración por disco, y el aislamiento por dispositivo y control que requirieron los ensayos de cierre. Se emplean las dependencias y el almacén existentes. La auditoría acumulada de P6 revisará duplicación y coste en esas rutas.
