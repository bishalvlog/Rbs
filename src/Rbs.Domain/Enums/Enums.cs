namespace Rbs.Domain.Enums;

public enum OrderType : byte { DineIn = 1, Takeaway = 2, Delivery = 3 }

public enum TableStatus : byte { Available = 1, Occupied = 2, Reserved = 3, Cleaning = 4 }

public enum ReservationStatus : byte { Booked = 1, Seated = 2, Cancelled = 3, NoShow = 4 }

public enum OrderStatus : byte { Open = 1, Billed = 2, Closed = 3, Cancelled = 4 }

public enum KotStatus : byte { New = 1, Preparing = 2, Ready = 3, Served = 4, Cancelled = 5 }

public enum OrderItemStatus : byte { Pending = 1, Sent = 2, Ready = 3, Served = 4, Void = 5 }

public enum DiscountType : byte { Percentage = 1, FlatAmount = 2 }

public enum DiscountAppliesTo : byte { Bill = 1, Items = 2 }

/// <summary>Where an error came from: the API itself, a user's request the rules refused, the database, an outside service, the web app or a background job.</summary>
public enum ErrorType : byte { Api = 1, User = 2, Database = 3, External = 4, Frontend = 5, Job = 6 }

public enum ErrorSeverity : byte { Info = 1, Warning = 2, Error = 3, Critical = 4 }

public enum ErrorSource : byte { Backend = 1, Frontend = 2 }

public enum ErrorStatus : byte { New = 1, InProgress = 2, Resolved = 3, Ignored = 4 }

/// <summary>Why a member's points changed: earned on a paid bill, redeemed on a bill, reversed by a void or refund, or adjusted by hand.</summary>
public enum LoyaltyTxnType : byte { Earned = 1, Redeemed = 2, Reversed = 3, Adjusted = 4 }

public enum BillStatus : byte { Unpaid = 1, PartiallyPaid = 2, Paid = 3, Void = 4, Refunded = 5 }

/// <summary>Advance = a reservation deposit applied to the final bill (gap I7).</summary>
public enum PaymentMethod : byte { Cash = 1, Card = 2, ESewa = 3, Khalti = 4, FonepayQr = 5, Credit = 6, Advance = 7 }

public enum PaymentStatus : byte { Success = 1, Failed = 2, Refunded = 3 }

/// <summary>What a Payments row represents.</summary>
public enum PaymentKind : byte { BillPayment = 1, Refund = 2, Deposit = 3, CreditSettlement = 4 }

public enum ShiftStatus : byte { Open = 1, Closed = 2 }

public enum StockTxnType : byte { Purchase = 1, Sale = 2, Wastage = 3, Adjustment = 4, Return = 5 }

public enum PurchaseOrderStatus : byte { Draft = 1, Ordered = 2, PartiallyReceived = 3, Received = 4, Cancelled = 5 }

public enum DiscountScope : byte { Bill = 1, Items = 2 }

/// <summary>Branding pictures an outlet can upload: the logo (top bar, sign-in, receipts) and a wide banner (sign-in page).</summary>
public enum OutletImageKind : byte { Logo = 1, Banner = 2 }
