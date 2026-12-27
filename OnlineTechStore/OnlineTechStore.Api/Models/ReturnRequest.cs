using OnlineTechStore.Api.Models.Enums;
using System.ComponentModel.DataAnnotations;

namespace OnlineTechStore.Api.Models
{
    public class ReturnRequest
    {
        public int Id { get; set; }

        public int OrderItemId { get; set; }

        public OrderItem OrderItem { get; set; } = null!;

        public int RequestedByUserId { get; set; }

        public User RequestedByUser { get; set; } = null!;

        [Required]
        [MaxLength(500)]
        public string Reason { get; set; } = string.Empty;

        public ReturnStatus Status { get; set; } = ReturnStatus.Requested;

        public bool RestockEligible { get; set; }

        public DateTime RequestedAt { get; set; }

        public DateTime UpdatedAt { get; set; }

        public string? RejectionReason { get; set; }

        public DateTime? CompletedAt { get; set; }

        public int? DecidedByStaffId { get; set; }

        public User? DecidedByStaff { get; set; }

        public DateTime? DecidedAt { get; set; }
    }
}
