using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Teams;

/// <summary>The protected Teams approval test projection.</summary>
[ReflectType]
public sealed class TeamsApprovalTest {
    /// <summary>The operation key binding.</summary>
    [DataMember(Name = "operationKey", IsRequired = true)]
    public string OperationKey { get; set; }

    /// <summary>The http status binding.</summary>
    [DataMember(Name = "httpStatus", IsRequired = true)]
    public int HttpStatus { get; set; }

    /// <summary>The result binding.</summary>
    [DataMember(Name = "result", IsRequired = true)]
    public string Result { get; set; }

    /// <summary>The receipt json binding.</summary>
    [DataMember(Name = "receiptJson", IsRequired = true)]
    public string ReceiptJson { get; set; }

    /// <summary>The receipt hash binding.</summary>
    [DataMember(Name = "receiptHash", IsRequired = true)]
    public string ReceiptHash { get; set; }

    /// <summary>The completed at binding.</summary>
    [DataMember(Name = "completedAt", IsRequired = true)]
    public long CompletedAt { get; set; }
}
