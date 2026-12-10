using OnlineTechStore.Api.Models.Enums;
using System.ComponentModel.DataAnnotations;

namespace OnlineTechStore.Api.Models
{
    public class User
    {
    
        public int Id { get; set; }

        [Required]
        [MaxLength(100)]
        public string Name { get; set; } = string.Empty;

        public UserRole Role { get; set; } = UserRole.Customer;
    }
}
