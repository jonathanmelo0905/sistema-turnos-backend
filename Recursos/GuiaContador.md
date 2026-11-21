# Guía para el contador · Azuenda · versión 1.5

Esta guía acompaña cada exportación contable de Azuenda. Explica de dónde sale cada cifra y qué información trae el paquete, para que el contador del negocio la aproveche.

## Aviso importante

Contabilidad de Azuenda es una **herramienta de apoyo** para que el negocio registre y controle sus cuentas: cobros, caja, gastos, pagos al equipo y cierres. **No es un software contable** y no constituye contabilidad oficial, estados financieros, facturación electrónica ni nómina electrónica.

Este paquete entrega, **organizada y trazable, la información financiera operativa que el negocio registró en Azuenda**. No sustituye los documentos soporte (facturas, extractos, nómina) ni la evaluación del contador. Para cerrar la contabilidad de un periodo, el contador puede necesitar información adicional (punto 10).

Las cifras dependen de lo que el negocio registra. Si encuentra un error o algo que no cuadra, escríbanos a **soporte@azuenda.com**: el equipo lo revisará.

## 1. Qué es y qué no es Azuenda

Azuenda es la agenda y el registro operativo de negocios de servicios: turnos, cobros de los servicios, caja diaria, gastos, liquidación de lo que gana cada persona del equipo y cierres de periodo.

**No es** un software contable, ni de facturación electrónica, ni de nómina electrónica. Los documentos que emite son internos ("Documento interno, no es factura"): el comprobante de liquidación, el reporte de cierre y el acta de caja. No calcula impuestos, retenciones, prestaciones sociales ni aportes, no lleva inventario y no aplica un marco contable. El punto 7 tiene la lista completa de límites.

## 2. Glosario de cifras

Cada cifra tiene un solo nombre. Todas están en pesos colombianos enteros. Son **cifras de gestión**: describen la operación del negocio y no equivalen por sí solas a ingresos, costos o resultados contables ni fiscales.

| Cifra | Qué es | Base | Fecha que decide el periodo | No incluye |
|---|---|---|---|---|
| **Producción (servicios atendidos)** | Valor de los servicios realizados: precio neto (después de descuentos) más adicionales. **No es el ingreso contable del periodo**: su reconocimiento depende de la prestación, la facturación y el marco contable aplicable | Devengado | Fecha del servicio | Propinas, cancelados |
| **Servicios cobrados** | Lo pagado de los servicios | Caja | Fecha real del pago | Propinas |
| **Dinero recibido** | Lo que entró a caja o banco: servicios cobrados más propinas | Caja | Fecha del pago | — |
| **Saldo de clientes por redimir** | Tarjetas de regalo o paquetes sin usar | — | Al corte | Hoy siempre 0: Azuenda aún no los vende |
| **Por cobrar a clientes** | Producción − lo cobrado de esos servicios − cortesías − marcados como no pagó | Devengado | Al corte | — |
| **Marcados como no pagó** | Servicios que el negocio marcó como no pagados, con motivo. **Siguen siendo cartera**: dar ese dinero por perdido (deterioro o castigo) lo decide el contador según su recuperabilidad | Devengado | Al corte | — |
| **Total de cartera pendiente** | Por cobrar a clientes + marcados como no pagó | Devengado | Al corte | — |
| **Gastos** | Gastos registrados vigentes | Caja | Fecha del gasto | Retiros del dueño, traslados, anticipos, pagos al equipo |
| **Costo del equipo** | Base prorrateada + comisión o variable + bonos − descuentos de remuneración. **No es el costo laboral completo** (punto 6). Si el periodo coincide con un cierre, es el del cierre; si no, es una estimación que `costo_equipo_periodo.csv` reconstruye persona por persona | La base de la comisión (abajo) | Periodo de la liquidación | Propinas, anticipos, cobros al trabajador, prestaciones y aportes |
| **Cobros al trabajador (recuperaciones)** | Compras de producto y daños que se descuentan a una persona | Caja | Periodo de la liquidación | — |
| **Resultado operativo (base caja)** | **Indicador de gestión, no estado de resultados**: servicios cobrados + ajustes de ingreso − gastos − ajustes de gasto − costo del equipo + recuperaciones | Caja | — | Impuestos, prestaciones, aportes, depreciación, costo de ventas |
| **Margen operativo** | Resultado operativo ÷ servicios cobrados | — | — | — |

**El pago al dueño.** Si el dueño tiene un esquema de pago en Azuenda, su base entra en el costo del equipo y baja el resultado operativo. Si ese pago es remuneración, honorarios o un retiro del propietario lo decide el contador (punto 6); según esa decisión, el resultado operativo cambia.

**Base de la comisión.** Cada negocio, y cada persona si se configura, comisiona "sobre lo cobrado" (por defecto: ingreso y costo en la misma base de caja) o "sobre lo atendido". Con "sobre lo atendido" el resultado operativo mezcla bases temporales distintas: compara un costo devengado (por fecha del servicio) contra un ingreso de caja (por fecha del pago). `resumen_periodo.csv` declara la base usada.

**Propinas (Ley 1935 de 2018).** Son voluntarias, **no son salario** y son de quienes participan en la cadena de servicios: el establecimiento no puede disponer de ellas. Sin un acuerdo de distribución, se reparten de forma equitativa, y el reparto no puede pasar de un mes. **Azuenda hoy asigna cada propina a quien atendió el servicio**; si el negocio tiene otro acuerdo, o sus liquidaciones superan un mes, debe aplicarlo y documentarlo por fuera. Detalle en el punto 6.

**Redondeo.** Pesos enteros. Las fracciones se redondean "lejos del cero": 502,5 pasa a 503 y −502,5 a −503.

## 3. Un mes de ejemplo

Cifras ficticias de un mes, para ver cómo se relacionan:

| Hecho | Valor |
|---|---|
| 120 servicios finalizados en el mes (precio neto 5.700.000 + adicionales 300.000) | Producción **6.000.000** |
| Cobros vigentes con fecha de pago en el mes (sin propinas) | Servicios cobrados **5.700.000** |
| …de esos, cobros de servicios de febrero | 200.000 |
| Propinas de los cobros del mes | 250.000 |
| Dinero recibido (5.700.000 + 250.000) | **5.950.000** |
| Servicios del mes marcados como no pagó (siguen siendo cartera) | 100.000 |
| Por cobrar (6.000.000 − 5.500.000 cobrado de servicios del mes − 100.000) | **400.000** |
| Gastos del mes | 1.200.000 |
| Ajuste de gasto: una factura de febrero que había quedado por menos | 50.000 |
| Costo del equipo (bases 1.500.000 + comisiones 1.380.000) | 2.880.000 |
| Cobro a una persona por una compra de producto | 30.000 |
| **Resultado operativo** (5.700.000 − 1.200.000 − 50.000 − 2.880.000 + 30.000) | **1.600.000** |
| Margen operativo (1.600.000 ÷ 5.700.000) | 28,1 % |

En la exportación de ese mes, la suma de `importe` vigente de `cobros.csv` da 5.700.000, la de `propina` da 250.000, la de `total` de `servicios_produccion.csv` da 6.000.000 y la de `valor` vigente de `gastos.csv` da 1.200.000. El ajuste de 50.000 aparece en `ajustes_y_rectificaciones.csv`, y la factura de febrero sigue intacta en el periodo de febrero. Los 100.000 marcados como no pagó siguen siendo cartera hasta que el contador decida otra cosa.

## 4. Mapa de las exportaciones

| Archivo | Una fila por | Para qué sirve |
|---|---|---|
| `resumen_periodo.csv` | Cifra | Las cifras del periodo, su fórmula y contra qué archivo concilian |
| `servicios_produccion.csv` | Servicio finalizado | Producción; cruza con `cobros.csv` por `cita_id` |
| `cobros.csv` | Cobro (pago de un cliente) | Servicios cobrados, propinas, medio y caja |
| `propinas.csv` | Cobro con propina | A quién se asignó, si está en custodia y en qué cierre se entregó |
| `gastos.csv` | Gasto | Gastos por categoría, proveedor y medio |
| `liquidaciones_personal.csv` | Persona en un cierre | Costo del equipo, total, pagado y pendiente |
| `costo_equipo_periodo.csv` | Persona | Cómo se llega al costo del equipo del periodo exportado: base prorrateada por los días, producción, comisión y costo |
| `anticipos.csv` | Anticipo | Lo adelantado y lo que falta descontar |
| `pagos_personal.csv` | Pago de una liquidación | Salidas de dinero al equipo |
| `sesiones_caja.csv` | Caja (un turno de caja) | Base, esperado, contado y diferencia |
| `movimientos_caja.csv` | Movimiento manual o consignación | Traslados, aportes y retiros del dueño, consignaciones |
| `ajustes_y_rectificaciones.csv` | Corrección | Ajustes, anulaciones de cierres y rectificativos |
| `bitacora.csv` | Registro de la bitácora | Quién hizo qué, cuándo, antes y después |

Todos los archivos traen el identificador de origen de cada fila, y los anulados van marcados, no se omiten. **Para sumar, filtre por el campo de estado de cada archivo:**

| Archivo | Filtro |
|---|---|
| `cobros.csv`, `propinas.csv`, `gastos.csv`, `anticipos.csv`, `pagos_personal.csv`, `movimientos_caja.csv` | `estado = vigente` |
| `liquidaciones_personal.csv` | `estado_cierre = vigente`: no sume las de cierres anulados ni reemplazados (un cierre rectificativo reemplaza al original) |
| `ajustes_y_rectificaciones.csv` | `estado = vigente` para los ajustes; las anulaciones y los rectificativos son eventos |
| `sesiones_caja.csv` | `estado = Cerrada` (una caja abierta todavía no tiene arqueo) |
| `servicios_produccion.csv`, `costo_equipo_periodo.csv`, `bitacora.csv` | Sin filtro |
 `diccionario_datos.csv` describe cada columna. Los CSV sirven como **fuente de información**; no son comprobantes contables listos para importar (no traen cuentas contables, terceros con NIT ni impuestos discriminados).

## 5. Correcciones

En Azuenda nada se borra: se anula con motivo, y la anulación queda en la bitácora.

- **Periodo abierto:** se anula el registro equivocado y se registra el correcto.
- **Periodo cerrado o caja cerrada:** el original no cambia. Se hace un **documento de ajuste** (AJU-0000) de ingreso o de gasto, con motivo y la autorización de alguien distinto de quien registró el original. El dueño puede autorizarse a sí mismo con motivo, y queda marcado como autoautorizado. El ajuste entra al periodo en que se hace, como "ajuste de periodos anteriores".
- **Liquidación ya cerrada:** un **ajuste posterior** (bono o descuento) entra en la siguiente liquidación, o el dueño hace un **cierre rectificativo** que reemplaza al original.
- **Anular un cierre** reabre el periodo. Los reportes lo señalan como "periodo reabierto".
- **Regularización:** un pago real de otro día que se registró tarde lleva su fecha real, el motivo y una autorización.

## 6. Naturaleza sugerida de cada concepto

Es una orientación para la contabilización. **La decide el contador** según las condiciones jurídicas, tributarias y contables de cada negocio.

| Concepto en Azuenda | Naturaleza sugerida |
|---|---|
| Servicios cobrados | Ingreso operacional, sujeto al reconocimiento contable que corresponda (prestación del servicio y facturación) |
| Propinas | Recaudo por cuenta de terceros (pasivo hasta su entrega); no son ingreso del negocio ni salario |
| Gastos | Gasto según su naturaleza y función (arriendo, servicios públicos, insumos…) |
| Costo del equipo | Depende del vínculo de cada persona, que Azuenda no conoce: con **contrato laboral**, salarios y comisiones salariales más prestaciones sociales, seguridad social y aportes, que Azuenda **no calcula**; con **prestación de servicios**, honorarios o servicios con sus soportes y retenciones; con **alquiler de puesto** o **participación comercial**, según el contrato. La denominación que use el negocio no determina el tipo de vínculo |
| Anticipos | Según su naturaleza: anticipo de salario, préstamo al trabajador (cuenta por cobrar) o anticipo a contratista (sujeto a legalización). Azuenda guarda la autorización del trabajador como una marca y una nota; el soporte escrito, su alcance y las cuotas los conserva el negocio (Código Sustantivo del Trabajo, arts. 149 y 151) |
| Cobros al trabajador | No asumir que son ingreso: recuperación (menor valor del gasto) u otro tratamiento según el caso y el soporte |
| Retiros y aportes del dueño | Movimientos patrimoniales con el propietario; nunca gasto ni ingreso operacional |
| Traslados y consignaciones | Movimiento entre efectivo, caja fuerte y bancos; no afectan el resultado |
| Diferencias de caja | Faltante o sobrante que se investiga antes de clasificar. Azuenda exige una explicación concreta de cada diferencia al cerrar o entregar la caja, y `sesiones_caja.csv` dice de dónde salió la base de apertura (la caja anterior o, en la primera, un saldo inicial o aporte) |
| Marcados como no pagó | Cartera pendiente; el deterioro o castigo lo reconoce el contador cuando corresponda |
| Cortesías | Descuento comercial del 100 % al cliente, con motivo y autorización; documentar su tratamiento |

**Propinas (Ley 1935 de 2018).** Son voluntarias, no constituyen salario y están destinadas a las personas que participan en la cadena de servicios. El establecimiento no puede disponer de ellas; si no hay un acuerdo de distribución, se reparten de forma equitativa, y el reparto no puede superar un mes. Hoy Azuenda asigna cada propina a quien atendió el servicio, la registra en custodia o entregada en el momento, y la entrega en custodia sale en la liquidación del periodo. Si el negocio tiene otro acuerdo de distribución, o sus periodos de liquidación superan un mes, debe aplicarlo y documentarlo por fuera.

## 7. Límites

Azuenda no hace lo siguiente. Si el negocio lo necesita, debe resolverlo con su contador o con otro sistema.

1. No calcula IVA, impuesto nacional al consumo, retenciones en la fuente ni ICA.
2. No determina si los servicios están gravados, exentos o excluidos.
3. No genera ni sustituye la factura electrónica de venta.
4. No genera el documento soporte de nómina electrónica.
5. No determina la procedencia fiscal de los gastos y no guarda sus soportes (en `gastos.csv`, `soporte` dice "no adjunto").
6. No calcula prestaciones sociales, seguridad social ni parafiscales. El "costo del equipo" no es el costo laboral completo.
7. No reconoce deterioro de cartera.
8. No incluye cuentas por pagar ni obligaciones que no se hayan registrado en el sistema.
9. No lleva inventarios ni consumo de productos.
10. No contempla activos fijos, depreciaciones ni amortizaciones.
11. No contempla préstamos bancarios, intereses ni obligaciones financieras.
12. No vende paquetes, tarjetas de regalo ni anticipos de clientes. Cuando existan, el dinero recibido por servicios pendientes de prestar no será ingreso devengado.
13. Registra los cobros con tarjeta o transferencia por su valor bruto, sin comisiones del datáfono o del banco ni retenciones.
14. Su "resultado operativo" es base caja y es un indicador de gestión, no la utilidad contable ni fiscal.
15. Si el periodo exportado no coincide exactamente con un cierre, el costo del equipo es una estimación (el resumen lo marca como "estimado").
16. Un servicio antiguo sin precio congelado cuenta 0 ("precio histórico no disponible"); nunca se usa el precio actual del catálogo.
17. Las cifras son tan completas como los registros del negocio. Un cobro o un gasto que no se registra no aparece.
18. Los días son de Colombia (America/Bogota).
19. Un gasto o anticipo en efectivo registrado después de cerrar la caja de ese día no se liga a esa caja: su arqueo ya mostró el faltante. Para unirlos, `sesiones_caja.csv` trae en la misma fila `salidas_efectivo_despues_del_cierre` (lo registrado después para los días de esa caja), junto a `diferencia` y `nota_cierre` (al menos 15 caracteres). (Cuando una salida es mayor que lo que hay en la caja, el sistema registra antes el aporte del dueño por lo que falta: en `movimientos_caja.csv` sale como "Aporte del dueño" con el motivo "Lo que faltaba para…" y, en `referencia`, el identificador de la salida que lo originó. Si esa salida se anula, el aporte se anula con ella.)

## 8. Evidencia de integridad

- **Bitácora encadenada.** Cada registro financiero guarda el hash SHA-256 del anterior de su empresa, así que un registro cambiado o borrado rompe la cadena. Las filas viejas se verifican con la versión 1 del cálculo y las nuevas con la versión 2 (`version_hash`).
- **Sello diario por correo.** Cada noche que hubo movimiento, el dueño recibe un correo con la cantidad de registros y el último hash. Con esos dos datos, en Contabilidad › Actividad › "Verificar con un correo", se comprueba que nadie borró ni rehízo registros después.
- **Manifiesto.** `manifiesto.csv` trae el SHA-256 de cada archivo. La exportación queda en la bitácora con el SHA-256 del manifiesto: si coincide, ningún archivo cambió después de generarse. Ese registro se escribe al terminar el paquete, así que no viene en él: se ve en Contabilidad › Actividad ("Exportación para el contador") o en `bitacora.csv` de la siguiente exportación.
- **Datos personales limitados.** Los clientes van por su identificador; los nombres del equipo se incluyen para conciliar; el documento y la cuenta de pago del equipo van enmascarados (••••4521); no hay direcciones IP. El paquete se maneja según la Ley 1581 de 2012.

## 9. Versión y control de cambios

| Versión de la guía | Esquema de exportación | Fecha | Cambio |
|---|---|---|---|
| 1 | 1.0 | 2026-11-15 | Primera versión, tras tres rondas de auditoría contable externa |
| 1.5 | 1.5 | 2026-11-21 | `pagos_personal.csv` con `origen` (la dueña, la caja o las cuentas de la empresa); `movimientos_caja.csv` trae también las entregas a personas y los retiros del dueño desde la caja fuerte |
| 1.4 | 1.3 | 2026-11-16 | `sesiones_caja.csv` con `salidas_efectivo_despues_del_cierre`; el aporte automático del dueño se anula con la salida que lo originó |
| 1.3 | 1.2 | 2026-11-16 | Verificación de cierre de los auditores: `liquidaciones_personal.csv` con `esquema_detalle`, `calculo_base` y `calculo_variable`; valores en español en todos los archivos (antes: Closed, Held, Mixed…); propina "Pagada en la liquidación"; origen de la base de la primera caja; "datos personales limitados"; límite 19 (faltantes de caja); la caja nunca queda en negativo: lo que falta se registra como aporte del dueño |
| 1.2 | 1.1 | 2026-11-15 | Segunda revisión del contador: total de cartera pendiente; `costo_equipo_periodo.csv` con el cálculo del costo estimado por persona; campo de estado de cada archivo para filtrar; autorización registrada en anulaciones y rectificativos; explicación obligatoria de las diferencias de caja y origen de la base; propinas (Ley 1935) a la vista en el punto 2 |
| 1.1 | 1.0 | 2026-11-15 | Aviso de alcance (herramienta de apoyo). Ajustes de un contador público: la producción no es ingreso contable; "no pagó" es cartera, no pérdida; el resultado operativo es un indicador de gestión; naturaleza por tipo de vínculo y de anticipo; propinas según la Ley 1935 de 2018; límites tributarios, laborales y financieros |

Un cambio en las columnas de los archivos sube la versión del esquema, que aparece en `LEEME.md`.

## 10. Contacto, fecha de corte y lo que el contador puede necesitar aparte

- **Fecha de corte y quién generó el archivo:** en `LEEME.md` (periodo, hora de generación en UTC y en Colombia, y usuario).
- **Preguntas sobre los registros del negocio:** el dueño o la persona que gestiona la contabilidad en Azuenda.
- **Preguntas sobre cómo calcula Azuenda o un posible error:** soporte@azuenda.com.

Para cerrar la contabilidad de un periodo, el contador suele necesitar además, **directamente del negocio**:

- **Información legal y tributaria:** razón social, NIT y dígito de verificación, tipo de persona, responsabilidades del RUT, actividad CIIU, municipio y obligaciones de retención. En Azuenda solo se registra el NIT (Ajustes de Contabilidad).
- **Ingresos y facturación:** facturas electrónicas, notas crédito y débito, impuestos generados y anticipos recibidos.
- **Gastos y compras:** facturas de proveedores o documentos soporte, NIT del proveedor, base, IVA, retenciones y gastos pendientes de pago.
- **Personal:** tipo de vinculación, contratos, novedades, prestaciones, seguridad social y nómina electrónica; para contratistas, sus cuentas de cobro o facturas y sus soportes.
- **Bancos y caja:** extractos bancarios y de datáfonos, comisiones, conciliaciones, saldos iniciales, préstamos y aportes o retiros de socios.
