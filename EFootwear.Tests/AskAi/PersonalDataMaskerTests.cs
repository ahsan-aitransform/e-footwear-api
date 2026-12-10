using EFootwear.BLL.AskAi.Services;

namespace EFootwear.Tests.AskAi;

public class PersonalDataMaskerTests
{
    [Theory]
    [InlineData("Call 0300-1234567 today", "Call [phone] today")]
    [InlineData("+92 300 1234567", "[phone]")]
    [InlineData("03001234567", "[phone]")]
    [InlineData("mail ali@example.com now", "mail [email] now")]
    [InlineData("CNIC 35202-1234567-1", "CNIC [cnic]")]
    public void Contact_data_is_hidden(string text, string expected) => Assert.Equal(expected, PersonalDataMasker.Mask(text));

    [Theory]
    [InlineData("Barcode 2000000123456")]
    [InlineData("Invoice 30012345678 of Rs 4,999")]
    [InlineData("Sold 1,234 pairs")]
    public void Barcodes_amounts_and_numbers_are_kept(string text) => Assert.Equal(text, PersonalDataMasker.Mask(text));
}
