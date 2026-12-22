using OnlineTechStore.Api.Models.Enums;

namespace OnlineTechStore.Api.Models
{
    public class Order
    {
        public int Id { get; set; }

        public int CustomerId { get; set; }

        public User Customer { get; set; } = null!;

        public OrderStatus Status { get; set; } = OrderStatus.Placed;

        public PaymentStatus PaymentStatus { get; set; }
            = PaymentStatus.NotRecorded;

        public DateTime OrderedAt { get; set; }

        public DateTime? DeliveredAt { get; set; }

        public ICollection<OrderItem> Items { get; set; }
            = new List<OrderItem>();
    }
}