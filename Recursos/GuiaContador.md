# Guía para el contador · Azuenda · versión 1

Esta guía acompaña cada exportación contable de Azuenda. Explica de dónde sale cada cifra para que el contador del negocio la use sin tener que preguntar. Se recomienda que un contador independiente revise esta versión 1.

## 1. Qué es y qué no es Azuenda

Azuenda es la agenda y el registro operativo de negocios de servicios: turnos, cobros de los servicios, caja diaria, gastos, liquidación de lo que gana cada persona del equipo y cierres de periodo.

**No es** un software contable, ni de facturación electrónica, ni de nómina electrónica. Los documentos que emite son internos ("Documento interno, no es factura"): el comprobante de liquidación, el reporte de cierre y el acta de caja. No calcula impuestos, retenciones, seguridad social, prestaciones ni depreciación, y no lleva inventario.

## 2. Glosario de cifras

Cada cifra tiene un solo nombre. Todas están en pesos colombianos enteros.

| Cifra | Qué es | Base | Fecha que decide el periodo | No incluye |
|---|---|---|---|---|
| **Producción (servicios atendidos)** | Precio neto de los servicios finalizados (después de descuentos) más sus adicionales | Devengado | Fecha del servicio | Propinas, cancelados |
| **Servicios cobrados** | Lo pagado de los servicios | Caja | Fecha real del pago | Propinas |
| **Dinero recibido** | Lo que entró a caja o banco: servicios cobrados más propinas | Caja | Fecha del pago | — |
| **Saldo de clientes por redimir** | Tarjetas de regalo o paquetes sin usar | — | Al corte | Hoy siempre 0: Azuenda aún no los vende |
| **Por cobrar a clientes** | Producción − lo cobrado de esos servicios − cortesías − "no pagó" | Devengado | Al corte | — |
| **Gastos** | Gastos registrados vigentes | Caja | Fecha del gasto | Retiros del dueño, traslados, anticipos, pagos al equipo |
| **Costo del equipo** | Base prorrateada + comisión o variable + bonos − descuentos de remuneración | La base de la comisión (abajo) | Periodo de la liquidación | Propinas, anticipos, cobros al trabajador |
| **Cobros al trabajador (recuperaciones)** | Compras de producto y daños que se descuentan a una persona | Caja | Periodo de la liquidación | — |
| **Resultado operativo (base caja)** | Servicios cobrados + ajustes de ingreso − gastos − ajustes de gasto − costo del equipo + recuperaciones | Caja | — | Impuestos, seguridad social, depreciación, costo de ventas |
| **Margen operativo** | Resultado operativo ÷ servicios cobrados | — | — | — |

**Base de la comisión.** Cada negocio, y cada persona si se configura, comisiona "sobre lo cobrado" (por defecto: ingreso y costo en la misma base de caja) o "sobre lo atendido" (el costo es devengado y se mezcla con un ingreso de caja). `resumen_periodo.csv` lo declara.

**Propinas.** Son de la persona que atendió, no ingreso del negocio. "En custodia" significa que el negocio la guarda y la paga en la liquidación. "Entregada" significa que se le dio en el momento (solo en efectivo) y no se vuelve a pagar.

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
| Servicios del mes marcados "no pagó" | 100.000 |
| Por cobrar (6.000.000 − 5.500.000 cobrado de servicios del mes − 100.000) | **400.000** |
| Gastos del mes | 1.200.000 |
| Ajuste de gasto: una factura de febrero que había quedado por menos | 50.000 |
| Costo del equipo (bases 1.500.000 + comisiones 1.380.000) | 2.880.000 |
| Cobro a una persona por una compra de producto | 30.000 |
| **Resultado operativo** (5.700.000 − 1.200.000 − 50.000 − 2.880.000 + 30.000) | **1.600.000** |
| Margen operativo (1.600.000 ÷ 5.700.000) | 28,1 % |

En la exportación de ese mes, la suma de `importe` vigente de `cobros.csv` da 5.700.000, la de `propina` da 250.000, la de `total` de `servicios_produccion.csv` da 6.000.000 y la de `valor` vigente de `gastos.csv` da 1.200.000. El ajuste de 50.000 aparece en `ajustes_y_rectificaciones.csv`, y la factura de febrero sigue intacta en el periodo de febrero.

## 4. Mapa de las exportaciones

| Archivo | Una fila por | Para qué sirve |
|---|---|---|
| `resumen_periodo.csv` | Cifra | Las cifras del periodo, su fórmula y contra qué archivo concilian |
| `servicios_produccion.csv` | Servicio finalizado | Producción; cruza con `cobros.csv` por `cita_id` |
| `cobros.csv` | Cobro (pago de un cliente) | Servicios cobrados, propinas, medio y caja |
| `propinas.csv` | Cobro con propina | De quién es, si está en custodia y en qué cierre se pagó |
| `gastos.csv` | Gasto | Gastos por categoría, proveedor y medio |
| `liquidaciones_personal.csv` | Persona en un cierre | Costo del equipo, total, pagado y pendiente |
| `anticipos.csv` | Anticipo | Lo adelantado y lo que falta descontar |
| `pagos_personal.csv` | Pago de una liquidación | Salidas de dinero al equipo |
| `sesiones_caja.csv` | Caja (un turno de caja) | Base, esperado, contado y diferencia |
| `movimientos_caja.csv` | Movimiento manual o consignación | Traslados, aportes y retiros del dueño, consignaciones |
| `ajustes_y_rectificaciones.csv` | Corrección | Ajustes, anulaciones de cierres y rectificativos |
| `bitacora.csv` | Registro de la bitácora | Quién hizo qué, cuándo, antes y después |

Todos los archivos traen el identificador de origen de cada fila, y los anulados van marcados con `estado = anulado`. Para las cifras, filtre por `estado = vigente`. `diccionario_datos.csv` describe cada columna.

## 5. Correcciones

En Azuenda nada se borra: se anula con motivo, y la anulación queda en la bitácora.

- **Periodo abierto:** se anula el registro equivocado y se registra el correcto.
- **Periodo cerrado o caja cerrada:** el original no cambia. Se hace un **documento de ajuste** (AJU-0000) de ingreso o de gasto, con motivo y la autorización de alguien distinto de quien registró el original. El dueño puede autorizarse a sí mismo con motivo, y queda marcado como autoautorizado. El ajuste entra al periodo en que se hace, como "ajuste de periodos anteriores".
- **Liquidación ya cerrada:** un **ajuste posterior** (bono o descuento) entra en la siguiente liquidación, o el dueño hace un **cierre rectificativo** que reemplaza al original.
- **Anular un cierre** reabre el periodo. Los reportes lo señalan como "periodo reabierto".
- **Regularización:** un pago real de otro día que se registró tarde lleva su fecha real, el motivo y una autorización.

## 6. Naturaleza sugerida de cada concepto

Es una sugerencia para orientar la contabilización. **La decide el contador.**

| Concepto en Azuenda | Naturaleza sugerida |
|---|---|
| Servicios cobrados | Ingreso operacional por servicios |
| Propinas | Recaudo a favor de terceros (el equipo); no es ingreso |
| Gastos | Gasto operacional según la categoría (arriendo, servicios públicos, insumos…) |
| Costo del equipo | Depende del vínculo de cada persona, que Azuenda no conoce: costo o gasto de personal si hay contrato laboral, honorarios o servicios si es prestación de servicios |
| Anticipos | Cuenta por cobrar a la persona hasta que se descuenta |
| Cobros al trabajador | Recuperación (menor valor del gasto u otro ingreso) |
| Retiros y aportes del dueño | Movimientos con el propietario; nunca gasto ni ingreso |
| Traslados y consignaciones | Movimiento entre efectivo, caja fuerte y bancos; no afectan el resultado |
| Diferencias de caja | Faltante o sobrante de caja |
| "No pagó" | Pérdida por cartera no cobrada |
| Cortesías | Descuento del 100 % al cliente (precio neto 0) |

## 7. Límites

- **Base caja.** El resultado operativo no es la utilidad contable. Falta lo que Azuenda no registra: impuestos, seguridad social, prestaciones, depreciación, costo de ventas e inventario.
- **Medios electrónicos en bruto.** Los cobros con tarjeta o transferencia van por el valor total, sin las comisiones del datáfono o del banco ni las retenciones.
- **Sin soportes.** Azuenda no guarda las facturas de los gastos: el negocio las conserva aparte. En `gastos.csv`, la columna `soporte` dice "no adjunto".
- **Costo del equipo estimado.** Si el periodo exportado no coincide exactamente con un cierre, el costo del equipo es una estimación con los esquemas vigentes de cada fecha, y `resumen_periodo.csv` lo marca como "(estimado)".
- **Precio histórico no disponible.** Un servicio antiguo sin precio congelado cuenta 0 (nunca se usa el precio actual del catálogo). `precio_neto` va vacío.
- **Lo que el negocio registra.** Las cifras son tan completas como los registros. Un cobro o un gasto que no se registra no aparece.
- **Fecha local.** Los días son de Colombia (America/Bogota).

## 8. Evidencia de integridad

- **Bitácora encadenada.** Cada registro financiero guarda el hash SHA-256 del anterior de su empresa, así que un registro cambiado o borrado rompe la cadena. Las filas viejas se verifican con la versión 1 del cálculo y las nuevas con la versión 2 (`version_hash`).
- **Sello diario por correo.** Cada noche que hubo movimiento, el dueño recibe un correo con la cantidad de registros y el último hash. Con esos dos datos, en Contabilidad › Actividad › "Verificar con un correo", se comprueba que nadie borró ni rehízo registros después.
- **Manifiesto.** `manifiesto.csv` trae el SHA-256 de cada archivo. La exportación queda en la bitácora con el SHA-256 del manifiesto: si coincide, ningún archivo cambió después de generarse.
- **Datos personales.** Los clientes van por su identificador. El documento y la cuenta de pago del equipo van enmascarados (••••4521).

## 9. Versión y control de cambios

| Versión de la guía | Esquema de exportación | Fecha | Cambio |
|---|---|---|---|
| 1 | 1.0 | 2026-11-15 | Primera versión, tras tres rondas de auditoría contable externa |

Un cambio en las columnas de los archivos sube la versión del esquema, que aparece en `LEEME.md`.

## 10. Contacto y fecha de corte

- **Fecha de corte y quién generó el archivo:** en `LEEME.md` (periodo, hora de generación en UTC y en Colombia, y usuario).
- **Preguntas sobre los registros del negocio:** el dueño o la persona que gestiona la contabilidad en Azuenda.
- **Preguntas sobre cómo calcula Azuenda:** soporte@azuenda.com.
