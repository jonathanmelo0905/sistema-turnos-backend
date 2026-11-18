using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // Foto de la galería de la página web de la empresa ("Sobre nosotros"). Máximo PaginaService.FotosMaximas por empresa;
    // el archivo vive en el almacén (galeria/{businessId}/...) y se borra al quitar la foto.
    public class BusinessPhoto
    {
        [Key]
        public Guid PhotoId { get; set; }

        public Guid BusinessId { get; set; }

        [Required, MaxLength(500)]
        public string Url { get; set; } = null!;

        public int SortOrder { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(BusinessId))]
        public Business Business { get; set; } = null!;
    }
}
