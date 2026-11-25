namespace AgendaApp.Services.Contabilidad
{
    // Servicio a cotizar (REGLAS-CONTABLES §5.4): reglas puras del valor que se fija al cobrar.
    public static class Cotizacion
    {
        // Null si el valor sirve; si no, el mensaje para la pantalla.
        // valor: lo que se fija para el servicio (sin adicionales); cobrado: cobros vigentes más sus ajustes de ingreso.
        public static string? Validar(decimal valor, decimal precioBase, decimal cobrado, decimal adicionales)
        {
            if (valor <= 0) return "Escribe el valor del servicio.";
            if (valor < precioBase)
                return $"El valor no puede ser menor al precio base ({CalculoPago.Pesos(precioBase)}).";
            if (cobrado > valor + adicionales)
                return $"Ya se cobraron {CalculoPago.Pesos(cobrado)}: el servicio más sus adicionales no pueden quedar por debajo de eso.";
            return null;
        }
    }
}
