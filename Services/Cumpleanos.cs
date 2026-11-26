namespace AgendaApp.Services
{
    // Cumpleaños del cliente (solo día y mes, sin año). Única validación para la web y el panel.
    public static class Cumpleanos
    {
        private static readonly byte[] DiasPorMes = { 31, 29, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };

        public const string Invalido = "Revisa el cumpleaños: elige el día y el mes, o deja los dos vacíos.";

        // Vacío (los dos null) es válido; uno sin el otro o una fecha que no existe (31 de febrero), no. El 29 de febrero sí.
        public static bool EsValido(byte? dia, byte? mes)
        {
            if (dia == null && mes == null) return true;
            if (dia == null || mes == null) return false;
            return mes >= 1 && mes <= 12 && dia >= 1 && dia <= DiasPorMes[mes.Value - 1];
        }

        // Días que faltan para el próximo cumpleaños desde hoy (0 = hoy; null sin cumpleaños). Quien nació el 29 de
        // febrero lo celebra el 28 en los años no bisiestos (igual que cumpleHoy en el panel).
        public static int? DiasPara(byte? dia, byte? mes, DateTime hoy)
        {
            if (!EsValido(dia, mes) || dia == null) return null;
            hoy = hoy.Date;
            for (var anio = hoy.Year; anio <= hoy.Year + 1; anio++)
            {
                var d = dia.Value == 29 && mes == 2 && !DateTime.IsLeapYear(anio) ? 28 : dia.Value;
                var fecha = new DateTime(anio, mes!.Value, d);
                if (fecha >= hoy) return (fecha - hoy).Days;
            }
            return null;
        }
    }
}
