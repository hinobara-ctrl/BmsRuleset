# Revisión de Extra Mode

## Alcance y referencias

- El baseline local, `origin/dev` en el fork y `upstream/dev` en Sebaex coincidían en `743e9cc923516aaf01687aa6f26e6542c9eaa0a2`. Se creó `fix/extra-mode-behavioral-parity` desde ese punto. La carpeta inicial era una copia de archivos sin `.git` y difería del baseline. El trabajo se hizo en un clon separado. [Baseline](https://github.com/Sebaex/BmsRuleset/commit/743e9cc923516aaf01687aa6f26e6542c9eaa0a2)
- La implementación de Sebaex corresponde a **Extra Mode**. El nombre y el commit inicial ya lo identifican. La correspondencia con `MakeExtraChart` incluye los umbrales 1.000/1.200, el carril más frecuente de cada sample, la herencia desde el slot anterior, los intervalos de 60.000/45.000/30.000 divididos por BPM y la alternancia en 10K y 14K. El código del proyecto OpenLR2 expone además `ADD NOTES` como opción independiente con probabilidad mediante `m_addnote`. Esta evidencia identifica el comportamiento implementado, aunque no establece qué fuente consultó el autor. [Sebaex](https://github.com/Sebaex/BmsRuleset/commit/2d36f0b8ef3bd3f196e90357cd73d5728de76f83) · [OpenLR2, reconstrucción de beta3](https://github.com/gomazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L24799) · [Opciones en el cargador](https://github.com/gomazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L26736)
- Se contrastó esa reconstrucción con OpenLR2 `a6efe2d789158baf9e1ffd669d5e8b6547a3b5e9`. Se ejecutó como referencia diferencial el `ExtraNoteModifier` de Endless Dream `9103bb10553b02d70ac04206d912dc7483a8eea3` con su jbms-parser `52c5ddcb6bf96a2688c36fee30586c89bfe49f99`. La compilación de BmsRuleset usó osu!lazer `169c0208248cf562a7c75a7a431e51c0e3dac0a1`. [OpenLR2 actual inspeccionado](https://github.com/gomazk/OpenLR2/blob/a6efe2d789158baf9e1ffd669d5e8b6547a3b5e9/LR2/LR2_bmsload.cpp#L1198) · [Modificador Java](https://github.com/seraxis/lr2oraja-endlessdream/blob/9103bb10553b02d70ac04206d912dc7483a8eea3/core/src/bms/player/beatoraja/pattern/ExtraNoteModifier.java) · [jbms-parser](https://github.com/seraxis/jbms-parser/tree/52c5ddcb6bf96a2688c36fee30586c89bfe49f99)

## P0 · Defectos reproducidos y cambios

| Hallazgo | Baseline observado | Resultado esperado y verificado |
|---|---|---|
| H1 · Minas | En `occupancy.bms`, promocionar BGM eliminaba la mina original. Un caso aislado también colocó un tap en el mismo carril y tiempo de una mina. | Se conserva la mina y se rechaza el destino que coincide con su tiempo. La mina sigue fuera del conteo de densidad y de las preferencias por sample. |
| H2 · LN | El inicio ya bloqueaba por coincidencia temporal. El cuerpo y la cola admitían taps, incluso cuando un LN anterior se extendía más allá de otro objeto. | El inicio, el cuerpo y la cola se reservan de forma inclusiva. El tiempo inmediatamente posterior vuelve a ser elegible si satisface la separación existente. |
| H3 · Destino DP | La quinta tecla de 10K, séptima de 14K y novena de 18K se descartaban incluso estando libres. En 18K un desplazamiento cruzó de un lado al otro. En un layout saturado se omitía la tecla homóloga libre. | El límite de la búsqueda usa teclas por lado. Los desplazamientos suceden dentro de cada lado y la tecla homóloga se considera al agotar la búsqueda. Los casos ejercitan las dos mitades de 18K, la alternancia 10K/14K y el scratch de ambos lados. |

El único archivo productivo es `BmsExtraChartProcessor.cs` (+73/−49 líneas). La lista de salida conserva las referencias a todos los objetos originales. El índice de ocupación por carril registra minas como instantes y LN como intervalos, con el mayor extremo acumulado para resolver intervalos solapados. Se consulta por búsqueda binaria junto al índice de inicios ya existente. En DP se conserva la prioridad por distancia y paridad y se respeta el orden de lados original cuando sus candidatos son válidos. El BGM se retira por índice únicamente al emitir un tap con el mismo tick, tiempo, sample y volumen.

## P1 y P2 · Generación y discrepancias

| Comportamiento | Evidencia y decisión |
|---|---|
| Asociación, aliases y elegibilidad | `generation.bms` coloca el slot `01` habitual en su carril preferente y `02`, alias de `01`, en el carril remapeado. El `03` exclusivo de BGM permanece en BGM. Java promociona los tres y busca a partir de sus promociones anteriores, comparando el índice WAV. La asociación de Sebaex coincide en su enfoque con `MakeExtraChart`. |
| Separación, BPM y densidad | A 750 ms, el segundo `01` va al carril 4 en Auto y al 3 en Level2. A 3.000 ms ambos niveles vuelven a elegir el 3 tras el cambio de BPM. Java repite el carril 1 a 500 y 750 ms. `depth` limita iteraciones en el mismo timeline. Auto y los niveles cambian separación entre notas en el ruleset. Se conservan los parámetros de Extra Mode. |
| Scratch, búsqueda y corte | Con scratch activo, Java reutiliza el carril 0 en varios instantes del fixture de ocupación. El ruleset sigue su orden de búsqueda por distancia. En el acorde saturado, ambos promocionan al scratch si está habilitado y conservan el evento BGM si está excluido. Java también promociona el evento a 6.000 ms, que el ruleset conserva tras la última nota jugable. |
| H5 · Simultáneos en Java | A 3.000 ms, `depth=1` deja `01` en el carril 3 y `02` en BGM. Con `depth=2`, `02` queda en el mismo carril y `01` desaparece de ambos destinos. `blank` se calcula antes del bucle y `TimeLine.setNote()` sustituye la nota. El ruleset verifica ocupación después de cada promoción y conserva ambas ocurrencias cuando los dos BGM son elegibles, incluidos duplicados idénticos. |

En la primera ronda, el diff de generación se limitó a las correcciones estructurales de P0. Quedaron abiertas las reglas de scratch en DP, los umbrales con LN, la precisión de los intervalos, el último timeline y la herencia de alias al cambiar de dígito. La reconstrucción consultada también contiene el límite DP por módulo. La corrección DP aplica el layout y la ocupación del ruleset como contrato. La ejecución Java es una prueba del modificador y su parser, mediante un adaptador de la superclase que descarta el indicador de asistencia. Las trazas diferenciales normalizan `(Tick, Time, Lane, SampleKey, NoteType, Duration)` y las filas BGM de los dos fixtures 5K. Java se probó a nivel de algoritmo, y la validación de audio en C# cubre los eventos y sus volúmenes.

## Validación

Los mismos 27 casos filtrados de Extra Mode dieron **10 correctos y 17 fallidos** en el baseline y **27 correctos** en el candidato. Las verificaciones incluyen determinismo, conservación de originales y de la multiplicidad de BGM, destino válido, ausencia de colisiones nuevas, conversiones posteriores y composición con No Mine. Pasaron también las **241 regresiones filtradas** de decodificación, conversión, consultas de timing, No Mine, Invert y Lane Random. Release compiló con SDK .NET 10.0.401. La compilación del candidato mostró dos advertencias de nulabilidad en archivos ajenos al cambio.

La tabla mide la mediana de siete aplicaciones de Extra Mode por chart después de una aplicación de calentamiento, fuera de decodificación y conversión. Los tiempos son una muestra acotada en una máquina, con distinta cantidad de promociones entre versiones.

| Chart real | Originales | BGM iniciales | Promociones baseline → candidato | Mediana baseline → candidato |
|---|---:|---:|---:|---:|
| `03_outlaw_spa.bms` | 1.666 | 2.833 | 979 → 905 | 6,792 → 5,022 ms |
| `_14ANOTHER.bms` | 1.689 | 1.895 | 1.004 → 1.005 | 8,511 → 4,662 ms |
| `7HYPER.bml` | 972 | 1.843 | 132 → 132 | 5,194 → 4,846 ms |

Para regenerar las trazas Java en Windows, usa los checkouts fijados arriba en `$endlessDream` y `$jbmsParser`, desde la raíz del ruleset. Los nombres de archivo siguen `fixture-depth-scratch.csv`.

```powershell
$fixtures = 'osu.Game.Rulesets.BmsRuleset.Tests/reference_fixtures/extra-mode'
$classes = Join-Path $env:TEMP 'bms-extra-mode-reference'
New-Item -ItemType Directory -Path $classes -Force | Out-Null
$parserSources = (Get-ChildItem "$jbmsParser/src" -Filter '*.java' -Recurse).FullName
$modifier = "$endlessDream/core/src/bms/player/beatoraja/pattern/ExtraNoteModifier.java"
javac -encoding UTF-8 -cp "$jbmsParser/lib/*" -d $classes @parserSources $modifier "$fixtures/ExtraModeReference.java"
java -cp "$classes;$jbmsParser/lib/*" bms.player.beatoraja.pattern.ExtraModeReference "$fixtures/occupancy.bms" 2 false
```

## Segunda ronda · H6 a H8

El punto de partida fue `a7d2b0f4e945f944f36a57e83360cbb927a98c39`, común a la rama local y publicada. El `dev` del fork y el de Sebaex coincidían en `743e9cc923516aaf01687aa6f26e6542c9eaa0a2`. [Baseline de la segunda ronda](https://github.com/hinobara-ctrl/BmsRuleset/commit/a7d2b0f4e945f944f36a57e83360cbb927a98c39)

**H6 confirmado.** El parser empaqueta los dígitos en campos de seis bits. Por eso `10` vale 64 y restarle uno produce 63, fuera de ambos alfabetos. En base 36, el predecesor es `0Z` (35). En base 62 es `0z` (61). La rama activa del BMS seleccionaba correctamente la base durante el parseo, pero el resultado de la conversión perdía ese dato. Ambos fixtures mantuvieron `10` y `11` como BGM en el baseline. El commit `d4b41939` propaga el indicador interno de base y usa el predecesor real al cruzar el límite. Ambos fixtures pasan a promocionar `10` y `11` a los carriles 3 y 5, con los mismos ticks, tiempos, samples y volúmenes. Los controles conservan BGM cuando falta el slot intermedio, el alias apunta a un recurso no elegible o `0Z` aparece en base 62. La prueba selecciona `#BASE 62` durante la materialización de una rama y reconvierte el beatmap antes de aplicar Extra Mode. Se conservan la codificación, la elegibilidad por recurso y el remapeo de carriles.

**H7 refutado como defecto.** OpenLR2 convierte la cabeza del LN en un evento jugable antes de llamar a `MakeExtraChart`. La cola de canal LN queda fuera del rango contado y el marcador `LNOBJ` se mueve a ese mismo rango de canales de cola. En el ruleset, la unidad de densidad es el objeto jugable. El gauge puede contar dos juicios para CN/HCN, con un propósito distinto. Pasaron en ambas versiones los siete casos que distinguen las separaciones iniciales de Auto en 999, 1.000, 1.199 y 1.200, Level1 en 999 y 1.000 y Level2 en 999, con taps, un LN y una mina. El conteo de densidad sigue usando un objeto por LN y excluye minas. La evidencia histórica procede de las dos fuentes reconstruidas de OpenLR2. [Conversión de canales LN](https://github.com/gomazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L26559) · [Conteo de `MakeExtraChart`](https://github.com/gomazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L24799)

**H8 confirmado.** Con una última nota normal, el BGM del límite se promociona y el posterior se conserva. Con un LN que termina a 5.250 ms, el baseline descarta BGM que aún cae dentro del gameplay, también cuando un tap a 4.000 ms empieza después de la cabeza. El candidato compara el tiempo del BGM con el mayor final jugable en milisegundos. Esto conserva el tiempo y tick proyectados por el parser, también con BPM y STOP dentro del LN. Un fixture a BPM 147 separa el tiempo del BGM y `StartTime + Duration` por una unidad de redondeo del tipo `double`. El corte y el índice de ocupación comparten el mismo margen de una unidad representable para el final de un LN con duración positiva, de modo que ese BGM se promociona a otro carril y el del siguiente tick permanece en BGM. La validación cubre la igualdad con el límite y la exclusión de una mina posterior del horizonte jugable.

### Validación de la segunda ronda

Los 42 casos filtrados de Extra Mode, incluidos los 27 de la primera ronda, pasaron de **37/42** en el baseline a **42/42**. Los cinco fallos iniciales fueron dos cadenas de alias y tres casos de final de LN. En la prueba intermedia, comparar directamente con `GetEndTime()` corrigió los dos cortes ordinarios y dejó fallando el caso fraccional. Pasaron **241/241** regresiones de la primera ronda. Release compiló con las mismas dos advertencias de nulabilidad ajenas a Extra Mode.

| Cambio | Líneas productivas añadidas | Eliminadas | Neto |
|---|---:|---:|---:|
| H6 · Base y predecesor de alias | 14 | 2 | +12 |
| H8 · Corte y ocupación al final jugable | 8 | 3 | +5 |
| **Total** | **22** | **5** | **+17** |

Los tres charts reales conservaron los mismos objetos, promociones y BGM. Sus trazas normalizadas tuvieron el mismo SHA-256 en el baseline, después de H6 y después de H8. Las aserciones verificaron por separado la conservación de los eventos de audio con su volumen y multiplicidad, la ausencia de colisiones, los carriles, el determinismo y las conversiones posteriores. Los tiempos siguientes son medianas de siete aplicaciones por chart tras una de calentamiento. Miden Extra Mode, con la decodificación y conversión fuera de la medición. La variación entre corridas limita las conclusiones de rendimiento.

| Chart real | Promociones en ambas versiones | Mediana baseline → candidato |
|---|---:|---:|
| `03_outlaw_spa.bms` | 905 | 5,470 → 5,008 ms |
| `_14ANOTHER.bms` | 1.005 | 6,191 → 6,075 ms |
| `7HYPER.bml` | 132 | 7,112 → 5,138 ms |

La densidad y los niveles manuales, la elegibilidad por recurso, el remapeo, el orden de búsqueda de carriles y la protección de minas conservan sus reglas. La comparación histórica se limita a la reconstrucción de OpenLR2. La comparación de rendimiento se limita a los tres charts de la primera ronda.

## Tercera ronda · Densidad y posiciones en ZOI y Pentagon

La rama local y la publicada partieron de `679f7f889f9bdc2be11dbda2e685382b6578f4c1`. El `dev` del fork y el de Sebaex coincidían en `743e9cc923516aaf01687aa6f26e6542c9eaa0a2`. Se verificaron los bytes de dos copias locales de cada chart. Ambos son 7K a 154 BPM, con medio compás en `#05902`, sin cambios de BPM, STOP ni decisiones RANDOM. La atribución en los bytes de ZOI es `obj:SUZUKAZEΛ`. El nombre QINGQIZ de la captura de Sebaex sigue siendo una discrepancia de metadatos. [Registro de ZOI](https://github.com/rib2bit/BMS-database/blob/2c7f52a19d5495689ee951d60644e33922c45daf/tables/SUZUKAZE%CE%9Bonly%E9%9B%A3%E6%98%93%E5%BA%A6/data.json) · [Registro de Pentagon](https://github.com/kkkkkst/bms-web/blob/21cc7108d3ff88298ca4189d75a321f22dee588c/tables/archives/HexaJoy/data.json)

| Chart | MD5 | SHA-256 | Originales, BGM y WAV |
|---|---|---|---|
| ZOI | `49cef425630875bd7d83e69bb76dbfea` | `a16fca8076ad54d303f4b3915984fd05663a6cd156bde7a254b05c0eecd8fbf0` | 2.170 taps de teclado, 5 LN, 11 scratches, 0 minas, 2.922 BGM, 497 WAV, RANK 3 y TOTAL 440 |
| Pentagon st4 | `a0e534d02c919996fef1f2a83c44c418` | `4fb18c030425b33f1cd7c841fd2af7e3a0fd267e2b5486928454720c566633e2` | 3.232 taps de teclado, 0 LN, scratches y minas, 5.067 BGM, 626 WAV, RANK 3 y TOTAL 600 |

### Ejecución y ajustes comparables

En osu!lazer se verificó la secuencia conversión → `IApplicableAfterBeatmapConversion` → procesamiento del beatmap. Se ejecutó `BmsModExtraMode` sobre conversiones del BMS nativo y se contrastó el baseline con la copia instrumentada. Las dos versiones anteriores ejecutaron el procesador extraído de cada SHA sobre la misma entrada nativa. Los snapshots coinciden en el parser para estos charts base 36 y sin ramas. Solo se activó Extra Mode. [Orden de `WorkingBeatmap`](https://github.com/ppy/osu/blob/169c0208248cf562a7c75a7a431e51c0e3dac0a1/osu.Game/Beatmaps/WorkingBeatmap.cs#L277)

Para OpenLR2 se compiló `MakeExtraChart` original de `a6efe2d789158baf9e1ffd669d5e8b6547a3b5e9` y `583a38503555e59c4bafa49d60b9d0714c9007c2`, con sus comparadores de tiempo. El adaptador de consola reprodujo el subconjunto utilizado por los dos archivos, con los canales de BGM, BGA, notas y LN, las marcas de compás, el tiempo acumulado y los `soundLoadID` preparados con el bloque de agrupación original. Ejecutó por separado la función intacta y una copia con contadores y verificó idéntica salida. Las entradas coincidieron en todos los ticks y slots BGM con multiplicidad, así como en los totales jugables por tipo. Los dos SHA reconstruidos dieron la misma salida registrada. La ejecución cubre la promoción, con `m_isExtra` activo, `m_addnote=0`, velocidad 1× y sin conversiones de layout, aleatorización ni assist. El cliente gráfico completo, resolución y reproducción de audio, ordenamientos posteriores y el binario histórico de LR2 quedaron fuera de la medición. [Activación](https://github.com/gomazk/OpenLR2/blob/a6efe2d789158baf9e1ffd669d5e8b6547a3b5e9/LR2/LR2_bmsload.cpp#L2987) · [Referencia anterior](https://github.com/gomazk/OpenLR2/blob/583a38503555e59c4bafa49d60b9d0714c9007c2/LR2f.cpp#L24799)

Las parejas de densidad son **Auto ↔ `m_extra=0`**, **Level1 ↔ `m_extra=1`** y **Level2 ↔ `m_extra=2`**. En ambos charts las tres parejas llegan al nivel efectivo máximo y producen la misma salida dentro de cada variante. OpenLR2 7K admite scratch como destino directo y tuvo **cero** candidatos con esa preferencia en los dos charts. Para estas entradas, `IncludeScratch=false` iguala los destinos habilitados. `IncludeScratch=true` añade la posibilidad de usarlo como alternativa en BmsRuleset y se midió por separado para reproducir el ajuste de Sebaex. La prueba pequeña de nueve objetos, a 120 BPM, sí distingue las tres parejas. Ambos motores añaden 0 en Auto, 1 en Level1 (2.400 ms, carril 5) y 2 en Level2 (también 2.300 ms, carril 1). [Configuración de OpenLR2](https://github.com/gomazk/OpenLR2/blob/a6efe2d789158baf9e1ffd669d5e8b6547a3b5e9/LR2/Scene02_Songselect.cpp#L459)

| Versión y ajuste | ZOI, promociones → total | Pentagon, promociones → total |
|---|---:|---:|
| Sebaex `743e9cc9`, Level1, scratch habilitado | 842 → 3.028 | 621 → 3.853 |
| Primera ronda `a7d2b0f4`, Level1, scratch habilitado | 842 → 3.028 | 621 → 3.853 |
| Baseline `679f7f88`, los tres niveles, scratch habilitado | 842 → 3.028 | 628 → 3.860 |
| Baseline `679f7f88`, los tres niveles, scratch deshabilitado | 498 → 2.684 | 210 → 3.442 |
| OpenLR2 reconstruido, las tres parejas | 1.453 → 3.639 | 462 → 3.694 |
| Candidato, las tres parejas, scratch deshabilitado | 1.453 → 3.639 | 460 → 3.692 |
| Candidato, los tres niveles, scratch habilitado | 1.913 → 4.099 | 1.025 → 4.257 |

Los totales cuentan cada LN una vez y los scratches son objetos separados. En ZOI, los 3.028 objetos del baseline con scratch incluyen 373 scratches, 11 originales y 362 añadidos. El contador de teclado da **2.655**, una explicación posible del «aprox. 2.600» de Sebaex. Su «aprox. 3.400» de LR2 histórico sigue siendo una observación externa.

### Ablación con Level1 e IncludeScratch=true

| Chart | A · Baseline | B · Prefijo | C · Respaldo | D · Ambos | D − B − C + A |
|---|---:|---:|---:|---:|---:|
| ZOI | 842 | 908 | 842 | 908 | 0 |
| Pentagon | 628 | 712 | 650 | 712 | −22 |

Los valores cuentan promociones. B/D conservan 715 de los eventos promocionados por A en ZOI y 361 en Pentagon. C conserva 842 en ZOI y 513 en Pentagon. C y D dan resultados distintos en Pentagon a pesar de que, una vez incorporado B, sumar C deja la salida de B intacta en estos dos charts. La interacción evita atribuir al respaldo una ganancia independiente de 22 en Pentagon.

| Chart y variante | Directos / heredados (IDs) | Promoción | Sin definición | Grupo no elegible | Sin predecesor o preferencia | Separación u ocupación | Horizonte |
|---|---:|---:|---:|---:|---:|---:|---:|
| ZOI A y C | 372 / 0 | 842 | 0 | 756 | 0 | 1.324 | 0 |
| ZOI B y D | 372 / 126 | 908 | 0 | 0 | 0 | 2.014 | 0 |
| ZOI OpenLR2 | 371 / 126 | 1.453 | 0 | 0 | 0 | 1.469 | 0 |
| Pentagon A | 407 / 15 | 628 | 831 | 1.356 | 140 | 2.112 | 0 |
| Pentagon B y D | 407 / 219 | 712 | 831 | 0 | 0 | 3.524 | 0 |
| Pentagon C | 407 / 28 | 650 | 831 | 1.356 | 0 | 2.230 | 0 |
| Pentagon OpenLR2 | 406 / 219 | 462 | 0 | 0 | 0 | 4.605 | 0 |

Cada ocurrencia BGM tiene exactamente un resultado terminal. En C# los IDs directos incluyen `ZY`, presente en objetos originales sin `#WAV`. OpenLR2 muestra asociaciones directas únicamente para slots declarados en la tabla. En Pentagon quedaron 831 ocurrencias BGM de ese único slot sin definición. El cargador de OpenLR2 deja su `soundLoadID` inicial en cero y el algoritmo llegó a promocionar 55 de ellas. BmsRuleset conserva las 831 en BGM y sigue exigiendo que toda promoción tenga una definición. Los `756` rechazos por grupo en ZOI A corresponden a 126 IDs. Los `1.356` de Pentagon A corresponden a 190 IDs y los `140` rechazos por predecesor corresponden a 12 IDs.

### Correcciones y diferencias causales

- **Separación temporal.** A 154 BPM el umbral es 194,80519480519482 ms. Restar dos tiempos proyectados que distan exactamente 24 ticks produce, por ejemplo, 194,8051948051948 ms. El baseline lo trataba como un intervalo demasiado corto. El caso mínimo falló en esa frontera y los controles de 0 y 23 ticks siguieron bloqueando el carril. Con la elegibilidad de A intacta, la comparación corregida añadió **809** promociones netas a ZOI (842 → 1.651) y **298** a Pentagon (628 → 926). Con D, subió de 908 a **1.913** en ZOI y de 712 a **1.025** en Pentagon. Truncar a milisegundos enteros como la referencia dio la misma salida en estos dos charts. Para producción se mantuvo la separación fraccional y se aplicó la comparación `double` del framework, que tolera el redondeo en la frontera. [Separación de OpenLR2](https://github.com/gomazk/OpenLR2/blob/a6efe2d789158baf9e1ffd669d5e8b6547a3b5e9/LR2/LR2_bmsload.cpp#L1350)
- **H9 confirmado.** `nullAtPos(2)` actúa sobre bytes del nombre completo según aparece en `#WAV`, después de mayúsculas. Las barras y directorios iniciales participan y un nombre de un byte conserva ese byte. El prefijo solo decide elegibilidad. La ruta y el slot de reproducción siguen siendo los originales. Una prueba con `霧.wav` y `霞.wav` agrupó en UTF-8 y separó en CP932, por lo que se incorporaron solo los prefijos ASCII en los que concuerdan ambos cargadores y se conservó la igualdad de ruta completa. En los charts reales todos los `#WAV` usan ASCII. [Asignación de grupos](https://github.com/gomazk/OpenLR2/blob/a6efe2d789158baf9e1ffd669d5e8b6547a3b5e9/LR2/LR2_bmsload.cpp#L2532) · [Truncado](https://github.com/gomazk/OpenLR2/blob/a6efe2d789158baf9e1ffd669d5e8b6547a3b5e9/LR2/strclass.cpp#L238)
- **H10 confirmado.** Un WAV elegible sin carril en el slot anterior parte de la preferencia 7. Los extractos reprodujeron el destino 7 en el caso 7K y la tecla real 5 en el caso 5K. Se reutilizó ese origen en la búsqueda existente, que valida cada destino. Los cuatro casos de H6 siguen comprobando el predecesor en su base. Los cruces consecutivos `0Z`/`0z` usan 3 → 5. En base 62 con `0Z` y en base 36 con el salto `0Y`, la ruta es 7 → 2 por respaldo. El slot `12` de recurso ajeno continúa en BGM y `13` elegible se prueba ahora como respaldo independiente. [Asignación de respaldo](https://github.com/gomazk/OpenLR2/blob/a6efe2d789158baf9e1ffd669d5e8b6547a3b5e9/LR2/LR2_bmsload.cpp#L1260-L1344)

### Posiciones con los ajustes equivalentes

Se compararon multiconjuntos de `(tick, slot)` y `(tick, slot, carril)`. La geometría compara `(tick, carril)` aunque cambie el sample. El carril 0 es scratch y el 1–7 corresponde al teclado. Los tiempos de ambos cargadores se alinean mediante tick y se conservan los duplicados.

| Candidato frente a OpenLR2 | Posiciones iguales por tick y carril | Eventos compartidos por tick y slot | Mismo tick, slot y carril | Solo BmsRuleset / solo OpenLR2 |
|---|---:|---:|---:|---:|
| ZOI | 1.453 | 1.076 | 748 | 377 / 377 |
| Pentagon | 427 | 272 | 233 | 188 / 190 |

Por ejemplo, a 1.753,246753 ms (tick 216), el slot `AK` de ZOI va al carril 3 en el candidato y al 6 en OpenLR2. En Pentagon, `9W` va al 6 y al 4. Alimentar experimentalmente a C# con el orden de visita de OpenLR2 para cada tick reconcilió las 1.453 posiciones **con sample** de ZOI. En Pentagon, subió de 233 a 385 coincidencias exactas y mantuvo el total de 460. Al excluir además los WAV sin definición en una copia diagnóstica de OpenLR2, los **460** eventos de Pentagon coincidieron en tick, slot y carril. El ruleset conserva el orden estable del BMS para BGM simultáneo y exige una definición WAV. El orden de `qsort` ante comparaciones iguales en la reconstrucción ejecutada depende del entorno y se usó únicamente como diagnóstico.

### Validación y alcance

Release compiló con SDK 10.0.401 contra osu!lazer `169c0208248cf562a7c75a7a431e51c0e3dac0a1`. Los casos filtrados pasaron de **49/54 a 54/54** y las **241/241** regresiones pasaron. Los charts principales mantuvieron originales y eventos con su tick, tiempo, slot, volumen y multiplicidad. Las pruebas comprobaron carriles válidos, ausencia de colisiones, determinismo y conversiones posteriores.

| Chart de regresión | Promociones baseline → frontera → prefijos → respaldo | Mediana baseline → final |
|---|---:|---:|
| `03_outlaw_spa.bms` | 905 → 1.152 → 1.445 → 1.445 | 5,226 → 6,713 ms |
| `_14ANOTHER.bms` | 1.005 → 1.005 → 1.227 → 1.701 | 6,683 → 5,396 ms |
| `7HYPER.bml` | 132 → 154 → 418 → 469 | 5,471 → 6,943 ms |

La frontera cambió también posiciones en `_14ANOTHER.bms` aunque mantuvo su conteo inicial. La medición es la mediana de siete aplicaciones después de una de calentamiento, con decodificación y conversión fuera del cronómetro. Cambia la cantidad de trabajo entre versiones y la muestra es acotada. El delta total fue **18 líneas productivas añadidas, 9 eliminadas y +9 netas** en `BmsExtraChartProcessor.cs`. Se conservan la densidad efectiva, la protección P0, el horizonte H8, la exclusión de WAV sin definición y las reglas de scratch. Se utilizaron los niveles existentes.

## Keep Long Notes

Por defecto, Extra Mode convierte las cabezas de LN, CN y HCN en notas normales, incluidas las de scratch. Los cuerpos liberados quedan disponibles para las promociones y las colas con sonido válido se oyen como acompañamiento. Activa **Keep Long Notes** para conservar los LN y el comportamiento previo de BmsRuleset. Con la opción desactivada, si la última nota era un LN, el límite de promoción pasa a ser el inicio jugable más tardío. Las colas posteriores conservan su lugar en la secuencia de audio.

La rama parte de `cd19b2e8a56f3a3066afe35bc4209cb7f0fd7457` porque las correcciones previas siguen fuera de `dev`. Al iniciar esta ronda, el `dev` de upstream y el del fork coincidían en `743e9cc923516aaf01687aa6f26e6542c9eaa0a2` y GitHub no devolvió un PR asociado a la rama anterior.

El cargador de OpenLR2 reduce a cero la duración antes de llamar a Extra Mode y mantiene las celdas de cierre fuera de los candidatos BGM. Con `remove-long-notes.bms`, el extracto ejecutable de `MakeExtraChart` promocionó el tick 288 al carril 1 y el 336 al carril 3. BmsRuleset con la opción desactivada obtuvo las mismas posiciones. Al conservar los LN, la primera promoción va al carril 3 para esquivarlos. BmsRuleset conserva además cada cola válida como BGM después de generar, con su tick, tiempo, sample y volumen, incluso si ya existe otro evento idéntico. [Cargador de OpenLR2](https://github.com/gomazk/OpenLR2/blob/a6efe2d789158baf9e1ffd669d5e8b6547a3b5e9/LR2/LR2_bmsload.cpp#L2987-L2995)
