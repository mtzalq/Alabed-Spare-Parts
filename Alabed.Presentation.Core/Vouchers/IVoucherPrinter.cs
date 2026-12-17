using Alabed.Printing;

namespace Alabed.Presentation.Core.Vouchers;

/// <summary>
/// Stage 11.2 (D17): host-side printing of a receipt/payment voucher. The screen hands over the print model; the host
/// turns it into a preview or paper. Optional, so a headless host keeps working without a printer.
/// </summary>
public interface IVoucherPrinter
{
    void Preview(VoucherPrintModel model);
    void PrintSilent(VoucherPrintModel model);
}
