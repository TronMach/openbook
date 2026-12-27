namespace OpenBook.Integration.Tests.Fuzz;

/// <summary>Valid samples of each format the fuzzer damages: most from the readers' own tests.</summary>
internal static class Seeds
{
    public const string Gs1Bracketed = "(01)09506000134352(17)270331(3103)001250(30)6(10)A-1";
    public const string Gs1Plain = "]C1020950600013435237241727033110A-1\u001d21S-9";

    /// <summary>The IRS portal's blank 1099-NEC template: a heading with a comma and a line break inside, then an example row.</summary>
    public const string IrisTemplate = "Form Type,Tax Year*,Payer TIN Type*,Payer Taxpayer ID Number*,Payer Name Type*,Payer Business or Entity Name Line 1,Payer Country*,"
        + "Payer Address Line 1*,Payer City/Town*,Payer State/Province/Territory*,\"Payer ZIP/Postal\nCode*\",Recipient TIN Type,Recipient Taxpayer ID Number,Recipient Name Type*,"
        + "Recipient Business or Entity Name Line 1,Recipient Country*,Recipient Address Line 1*,Recipient City/Town*,Recipient State/Province/Territory*,Recipient ZIP/Postal Code*,"
        + "2nd TIN Notice,Box 1a - Nonemployee Compensation,\"Box 2 - Payer made direct sales totaling $5,000 or more\",Box 4 - Federal income tax withheld\r\n1099-NEC,2026\r\n";

    public static OpenBook.Domain.Purchases.IrisReturn IrisReturn { get; } = new(2026,
        OpenBook.Domain.Purchases.IrisParty.Read("Studio", null, "98-7654321", "5 Elm Rd\nDover, DE 19901", null, []),
        OpenBook.Domain.Purchases.IrisParty.Read("Dana Designs", null, "12-3456789", "1 Main St\nDover, DE 19901", null, []),
        OpenBook.Domain.Purchases.Form1099Box.NecNonemployeeCompensation, 5_000m, 0m);

    /// <summary>
    /// A small Excel workbook as Excel writes one: a hidden first sheet, then the list, with shared and inline texts,
    /// numbers, a date and a skipped row. <paramref name="stored"/> leaves its parts uncompressed, so damage reaches the
    /// XML inside instead of only the packing.
    /// </summary>
    public static byte[] Workbook(bool stored = false, string? sheet = null, string? sharedStrings = null)
    {
        const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var file = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string name, string xml)
            {
                var entry = zip.CreateEntry(name, stored ? System.IO.Compression.CompressionLevel.NoCompression : System.IO.Compression.CompressionLevel.Optimal);
                using var writer = new StreamWriter(entry.Open(), new System.Text.UTF8Encoding(false));
                writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" + xml);
            }

            Part("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
            Part("xl/workbook.xml",
                $"<workbook xmlns=\"{Main}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><workbookPr/><sheets>"
                + "<sheet name=\"Notes\" sheetId=\"1\" state=\"hidden\" r:id=\"rId1\"/><sheet name=\"Customers\" sheetId=\"2\" r:id=\"rId2\"/></sheets></workbook>");
            Part("xl/_rels/workbook.xml.rels",
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>"
                + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/>"
                + "</Relationships>");
            Part("xl/styles.xml",
                $"<styleSheet xmlns=\"{Main}\"><numFmts count=\"2\"><numFmt numFmtId=\"164\" formatCode=\"[$-409]d\\-mmm\\-yy;@\"/>"
                + "<numFmt numFmtId=\"165\" formatCode=\"#,##0.00\\ &quot;USD&quot;\"/></numFmts>"
                + "<cellXfs count=\"4\"><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/><xf numFmtId=\"164\"/><xf numFmtId=\"165\"/></cellXfs></styleSheet>");
            Part("xl/sharedStrings.xml", sharedStrings ??
                $"<sst xmlns=\"{Main}\" count=\"6\" uniqueCount=\"6\"><si><t>Customer</t></si><si><t>Email</t></si><si><t>Terms</t></si>"
                + "<si><r><t>Acme </t></r><r><rPr><b/></rPr><t xml:space=\"preserve\">Tools, Inc.</t></r><rPh sb=\"0\" eb=\"1\"><t>akume</t></rPh></si>"
                + "<si><t>ap@acme.example</t></si><si><t>Net 30</t></si></sst>");
            Part("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{Main}\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Not the list</t></is></c></row></sheetData></worksheet>");
            Part("xl/worksheets/sheet2.xml", sheet ??
                $"<worksheet xmlns=\"{Main}\"><dimension ref=\"A1:F4\"/><sheetData>"
                + "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c><c r=\"C1\" t=\"s\"><v>2</v></c>"
                + "<c r=\"D1\" t=\"inlineStr\"><is><t>Since</t></is></c><c r=\"E1\" t=\"inlineStr\"><is><t>Limit</t></is></c><c r=\"F1\" t=\"inlineStr\"><is><t>Notes</t></is></c></row>"
                + "<row r=\"2\"><c r=\"A2\" t=\"s\"><v>3</v></c><c r=\"B2\" t=\"s\"><v>4</v></c><c r=\"C2\" t=\"s\"><v>5</v></c>"
                + "<c r=\"D2\" s=\"1\"><v>46023</v></c><c r=\"E2\" s=\"3\"><f>1100*3</f><v>3300.0000000000005</v></c>"
                + "<c r=\"F2\" t=\"str\"><f>\"Line one\"&amp;CHAR(10)&amp;\"said \"\"hi\"\"\"</f><v>Line one\nsaid \"hi\"</v></c></row>"
                + "<row r=\"4\"><c r=\"A4\" t=\"inlineStr\"><is><t>Globex</t></is></c><c r=\"D4\" s=\"2\"><v>45000.5</v></c><c r=\"E4\" t=\"b\"><v>1</v></c><c r=\"F4\" t=\"e\"><v>#N/A</v></c></row>"
                + "</sheetData></worksheet>");
        }

        return file.ToArray();
    }

    /// <summary>
    /// The smallest TrueType file <c>FontCoverage</c> reads: a table directory with only "cmap", holding one Unicode
    /// subtable of format 4 (A to Z, and the closing 0xFFFF segment) or 12 (A to Z and one emoji).
    /// </summary>
    public static byte[] MinimalFont(int format)
    {
        var cmap = new List<byte>();
        void U16(int v) => cmap.AddRange([(byte)(v >> 8), (byte)v]);
        void U32(long v) => cmap.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        U16(0);
        U16(1);
        U16(3);
        U16(format == 12 ? 10 : 1);
        U32(12);
        if (format == 12)
        {
            (long Start, long End, long Glyph)[] groups = [(0x41, 0x5A, 1), (0x1F600, 0x1F600, 27)];
            U16(12);
            U16(0);
            U32(16 + groups.Length * 12);
            U32(0);
            U32(groups.Length);
            foreach (var (start, end, glyph) in groups)
            {
                U32(start);
                U32(end);
                U32(glyph);
            }
        }
        else
        {
            U16(4);
            U16(32);
            U16(0);
            U16(4);
            U16(4);
            U16(1);
            U16(0);
            U16(0x5A);
            U16(0xFFFF);
            U16(0);
            U16(0x41);
            U16(0xFFFF);
            U16((1 - 0x41) & 0xFFFF);
            U16(1);
            U16(0);
            U16(0);
        }

        var font = new List<byte> { 0, 1, 0, 0, 0, 1, 0, 16, 0, 0, 0, 0 };
        font.AddRange("cmap"u8.ToArray());
        font.AddRange([0, 0, 0, 0, 0, 0, 0, 28]);
        font.AddRange([(byte)(cmap.Count >> 24), (byte)(cmap.Count >> 16), (byte)(cmap.Count >> 8), (byte)cmap.Count]);
        font.AddRange(cmap);
        return [.. font];
    }

    public const string Iif =
        "!ACCNT\tNAME\tACCNTTYPE\tDESC\tACCNUM\r\n" +
        "ACCNT\tBusiness Checking\tBANK\tMain account\t1010\r\n" +
        "ACCNT\tConsulting Income\tINC\t\t4010\r\n" +
        "ACCNT\tOffice\tEXP\t\t\r\n" +
        "ACCNT\tOffice:Supplies\tEXP\t\t\r\n" +
        "ACCNT\tEstimates\tNONPOSTING\t\t\r\n" +
        "!CUST\tNAME\tCOMPANYNAME\tEMAIL\tBADDR1\tBADDR2\r\n" +
        "CUST\tAcme Ltd\tAcme Limited\tap@acme.test\t1 Main St\tSpringfield\r\n" +
        "!VEND\tNAME\tADDR1\t1099\r\n" +
        "VEND\tJane Contractor\t\tY\r\n" +
        "!INVITEM\tNAME\tINVITEMTYPE\tACCNT\tPRICE\r\n" +
        "INVITEM\tConsulting\tSERV\tConsulting Income\t100\r\n" +
        "!TRNS\tTRNSTYPE\tDATE\tACCNT\tNAME\tAMOUNT\tDOCNUM\tMEMO\r\n" +
        "!SPL\tTRNSTYPE\tDATE\tACCNT\tNAME\tAMOUNT\tDOCNUM\tMEMO\r\n" +
        "!ENDTRNS\r\n" +
        "TRNS\tGENERAL JOURNAL\t03/02/2026\tBusiness Checking\t\t250.00\t7\tOpening\r\n" +
        "SPL\tGENERAL JOURNAL\t03/02/2026\tConsulting Income\tAcme Ltd\t-250.00\t7\t\r\n" +
        "ENDTRNS\r\n";

    public const string Qbxml = """
        <?xml version="1.0" ?>
        <?qbxml version="13.0"?>
        <QBXML><QBXMLMsgsRs>
          <CompanyQueryRs statusCode="0"><CompanyRet><CompanyName>Rock Castle</CompanyName><LegalCompanyName>Rock Castle LLC</LegalCompanyName><EIN>12-3456789</EIN></CompanyRet></CompanyQueryRs>
          <AccountQueryRs statusCode="0">
            <AccountRet><Name>Checking</Name><FullName>Checking</FullName><Sublevel>0</Sublevel><AccountType>Bank</AccountType><AccountNumber>1000</AccountNumber></AccountRet>
            <AccountRet><Name>Consulting</Name><FullName>Consulting</FullName><Sublevel>0</Sublevel><AccountType>Income</AccountType><TaxLineInfoRet><TaxLineID>1</TaxLineID><TaxLineName>Sch C: Gross receipts or sales</TaxLineName></TaxLineInfoRet></AccountRet>
          </AccountQueryRs>
          <CustomerQueryRs statusCode="0">
            <CustomerRet><Name>Acme</Name><FullName>Acme</FullName><Sublevel>0</Sublevel><CompanyName>Acme Inc</CompanyName><Email>ap@acme.test</Email>
              <BillAddress><Addr1>1 Main St</Addr1><City>Springfield</City><State>IL</State><PostalCode>62701</PostalCode></BillAddress></CustomerRet>
            <CustomerRet><Name>Project X</Name><FullName>Acme:Project X</FullName><Sublevel>1</Sublevel></CustomerRet>
          </CustomerQueryRs>
          <VendorQueryRs statusCode="0"><VendorRet><Name>Paper Co</Name><IsVendorEligibleFor1099>true</IsVendorEligibleFor1099></VendorRet></VendorQueryRs>
          <ItemServiceQueryRs statusCode="0"><ItemServiceRet><Name>Hourly</Name><FullName>Hourly</FullName>
            <SalesOrPurchase><Desc>Consulting hour</Desc><Price>150.00</Price><AccountRef><FullName>Consulting</FullName></AccountRef></SalesOrPurchase></ItemServiceRet></ItemServiceQueryRs>
          <JournalEntryQueryRs statusCode="0"><JournalEntryRet><TxnDate>2026-02-01</TxnDate><RefNumber>JE-7</RefNumber><Memo>Opening cash</Memo>
            <JournalDebitLine><AccountRef><FullName>Checking</FullName></AccountRef><Amount>500.00</Amount></JournalDebitLine>
            <JournalCreditLine><AccountRef><FullName>Consulting</FullName></AccountRef><Amount>500.00</Amount></JournalCreditLine>
          </JournalEntryRet></JournalEntryQueryRs>
          <GeneralDetailReportQueryRs statusCode="0"><ReportRet><ReportTitle>Journal</ReportTitle>
            <ColDesc colID="1"><ColTitle titleRow="1" value="Trans #"/><ColType>TxnNumber</ColType></ColDesc>
            <ColDesc colID="2"><ColTitle titleRow="1" value="Date"/><ColType>Date</ColType></ColDesc>
            <ColDesc colID="3"><ColTitle titleRow="1" value="Account"/><ColType>Account</ColType></ColDesc>
            <ColDesc colID="4"><ColTitle titleRow="1" value="Debit"/><ColType>Debit</ColType></ColDesc>
            <ColDesc colID="5"><ColTitle titleRow="1" value="Credit"/><ColType>Credit</ColType></ColDesc>
            <ReportData>
              <DataRow rowNumber="1"><ColData colID="1" value="12"/><ColData colID="2" value="2026-03-01"/><ColData colID="3" value="1000 · Checking"/><ColData colID="4" value="75.00"/></DataRow>
              <DataRow rowNumber="2"><ColData colID="3" value="Consulting"/><ColData colID="5" value="75.00"/></DataRow>
              <SubtotalRow rowNumber="3"><ColData colID="4" value="75.00"/><ColData colID="5" value="75.00"/></SubtotalRow>
            </ReportData></ReportRet></GeneralDetailReportQueryRs>
        </QBXMLMsgsRs></QBXML>
        """;

    public const string QuickBooksOnline = """
        [
          {"QueryResponse": {"CompanyInfo": [{"CompanyName": "Bo's Bakery", "LegalName": "Bo LLC", "Country": "US"}]}},
          {"QueryResponse": {"Account": [
            {"Id": "35", "Name": "Checking", "FullyQualifiedName": "Checking", "AccountType": "Bank", "AcctNum": "1000"},
            {"Id": "79", "Name": "Sales", "FullyQualifiedName": "Sales", "AccountType": "Income"},
            {"Id": "80", "Name": "Online", "FullyQualifiedName": "Sales:Online", "AccountType": "Income"}
          ]}, "time": "2026-03-01T10:00:00-08:00"},
          {"QueryResponse": {"Customer": [{"DisplayName": "Bo's Bakery", "PrimaryEmailAddr": {"Address": "bo@bakery.test"}}]}},
          {"QueryResponse": {"JournalEntry": [{"TxnDate": "2026-03-05", "DocNumber": "12", "PrivateNote": "Web sales",
            "Line": [
              {"Amount": 80.0, "Description": "Deposit", "DetailType": "JournalEntryLineDetail", "JournalEntryLineDetail": {"PostingType": "Debit", "AccountRef": {"value": "35", "name": "Checking"}}},
              {"Amount": 80.0, "DetailType": "JournalEntryLineDetail", "JournalEntryLineDetail": {"PostingType": "Credit", "AccountRef": {"value": "80", "name": "Online"}}}
            ]}]}}
        ]
        """;

    public const string GnuCash = """
        <?xml version="1.0" encoding="utf-8" ?>
        <gnc-v2 xmlns:gnc="http://www.gnucash.org/XML/gnc" xmlns:act="http://www.gnucash.org/XML/act" xmlns:book="http://www.gnucash.org/XML/book"
                xmlns:cmdty="http://www.gnucash.org/XML/cmdty" xmlns:trn="http://www.gnucash.org/XML/trn" xmlns:split="http://www.gnucash.org/XML/split"
                xmlns:ts="http://www.gnucash.org/XML/ts" xmlns:slot="http://www.gnucash.org/XML/slot">
        <gnc:book version="2.0.0">
          <gnc:account version="2.0.0"><act:name>Root Account</act:name><act:id type="guid">root</act:id><act:type>ROOT</act:type></gnc:account>
          <gnc:account version="2.0.0"><act:name>Assets</act:name><act:id type="guid">assets</act:id><act:type>ASSET</act:type><act:parent type="guid">root</act:parent></gnc:account>
          <gnc:account version="2.0.0"><act:name>Checking</act:name><act:id type="guid">checking</act:id><act:type>BANK</act:type><act:code>1010</act:code><act:parent type="guid">assets</act:parent></gnc:account>
          <gnc:account version="2.0.0"><act:name>Expenses</act:name><act:id type="guid">expenses</act:id><act:type>EXPENSE</act:type><act:parent type="guid">root</act:parent></gnc:account>
          <gnc:account version="2.0.0"><act:name>Supplies</act:name><act:id type="guid">supplies</act:id><act:type>EXPENSE</act:type><act:parent type="guid">expenses</act:parent></gnc:account>
          <gnc:transaction version="2.0.0">
            <trn:id type="guid">t1</trn:id>
            <trn:currency><cmdty:space>CURRENCY</cmdty:space><cmdty:id>USD</cmdty:id></trn:currency>
            <trn:num>101</trn:num>
            <trn:date-posted><ts:date>2026-03-10 10:59:00 +0000</ts:date></trn:date-posted>
            <trn:description>Office supplies</trn:description>
            <trn:splits>
              <trn:split><split:id type="guid">s1</split:id><split:value>4250/100</split:value><split:account type="guid">supplies</split:account></trn:split>
              <trn:split><split:id type="guid">s2</split:id><split:value>-4250/100</split:value><split:account type="guid">checking</split:account></trn:split>
            </trn:splits>
          </gnc:transaction>
        </gnc:book>
        </gnc-v2>
        """;

    public const string XeroChart = "*Code,*Name,*Type,*Tax Code,Description\n090,Business Bank,Bank,No VAT,\n200,Sales,Revenue,20% (VAT on Income),\n610,Accounts Receivable,Current Asset,No VAT,\n";
    public const string XeroContacts = "*ContactName,EmailAddress,POAddressLine1,POCity,IsSupplier\nRed Ltd,red@test.example,1 High St,Leeds,false\nPaper Ltd,,,,true\n";
    public const string XeroJournal = "*Narration,*Date,Description,*AccountCode,*TaxRate,*Amount\nCash sales,2026-03-31,Till,090,No VAT,250.00\nCash sales,2026-03-31,Till,200,No VAT,-250.00\n";

    public const string Wave =
        "Transaction ID,Transaction Date,Account Name,Transaction Description,Transaction Line Description,Amount (One column),Debit Amount (Two Column Approach),Credit Amount (Two Column Approach),Customer,Vendor,Account Group,Account Type\n" +
        "T1,2026-04-02,Cash on Hand,Invoice payment,,120.00,120.00,,Dana Co,,Assets,Cash and Bank\n" +
        "T1,2026-04-02,Design Income,Invoice payment,Logo,-120.00,,120.00,Dana Co,,Income,Income\n" +
        "T2,2026-04-03,Software,Monthly plan,,30.00,30.00,,,Tools Inc,Expenses,Operating Expense\n" +
        "T2,2026-04-03,Cash on Hand,Monthly plan,,-30.00,,30.00,,Tools Inc,Assets,Cash and Bank\n";

    public const string FreshBooks = "Organization,First Name,Last Name,Email,Business Phone,Address,City,Province/State,Postal/Zip\nNorth Studio,Ana,Lee,ana@north.test,555-0100,9 Elm St,Portland,OR,97201\n,Sam,Ortiz,sam@test.example,,,,,\n";

    public const string SgmlOfx = """
        OFXHEADER:100
        DATA:OFXSGML
        VERSION:102

        <OFX>
        <SIGNONMSGSRSV1><SONRS><STATUS><CODE>0<SEVERITY>INFO</STATUS><DTSERVER>20260331120000<LANGUAGE>ENG</SONRS></SIGNONMSGSRSV1>
        <BANKMSGSRSV1><STMTTRNRS><TRNUID>1<STMTRS><CURDEF>USD
        <BANKACCTFROM><BANKID>011000015<ACCTID>000123456789<ACCTTYPE>CHECKING</BANKACCTFROM>
        <BANKTRANLIST><DTSTART>20260301<DTEND>20260331
        <STMTTRN><TRNTYPE>DEBIT<DTPOSTED>20260302120000.000[-5:EST]<TRNAMT>-45.20<FITID>F100<NAME>AMZN MKTP US*2K4<MEMO>Office supplies</STMTTRN>
        <STMTTRN><TRNTYPE>CHECK<DTPOSTED>20260305<TRNAMT>-1200.00<FITID>F101<CHECKNUM>1001<NAME>CHECK 1001</STMTTRN>
        <STMTTRN><TRNTYPE>CREDIT<DTPOSTED>20260310<TRNAMT>2500.00<FITID>F102<NAME>ACME CORP &amp; SONS</STMTTRN>
        </BANKTRANLIST>
        <LEDGERBAL><BALAMT>1254.80<DTASOF>20260331</LEDGERBAL>
        </STMTRS></STMTTRNRS></BANKMSGSRSV1>
        </OFX>
        """;

    public const string XmlOfx = """
        <?xml version="1.0" encoding="UTF-8"?>
        <?OFX OFXHEADER="200" VERSION="220"?>
        <OFX><CREDITCARDMSGSRSV1><CCSTMTTRNRS><CCSTMTRS><CURDEF>USD</CURDEF>
        <CCACCTFROM><ACCTID>4111111111111111</ACCTID></CCACCTFROM>
        <BANKTRANLIST>
        <STMTTRN><TRNTYPE>DEBIT</TRNTYPE><DTPOSTED>20260304</DTPOSTED><TRNAMT>-19,99</TRNAMT><FITID>C1</FITID><NAME>SPOTIFY</NAME></STMTTRN>
        <STMTTRN><TRNTYPE>CREDIT</TRNTYPE><DTPOSTED>20260320</DTPOSTED><TRNAMT>500.00</TRNAMT><FITID>C2</FITID><NAME>PAYMENT THANK YOU</NAME></STMTTRN>
        </BANKTRANLIST></CCSTMTRS></CCSTMTTRNRS></CREDITCARDMSGSRSV1></OFX>
        """;

    /// <summary>A QuickBooks Desktop item list (Export all items): a blank first column, its own column names, a sales tax row.</summary>
    public const string QuickBooksItems =
        ",\"Active Status\",\"Type\",\"Item\",\"Description\",\"Sales Tax Code\",\"Account\",\"COGS Account\",\"Asset Account\",\"Quantity On Hand\",\"Cost\",\"Preferred Vendor\",\"Price\",\"Reorder Pt (Min)\",\"MPN\",\"Pack Size\"\n" +
        ",\"Active\",\"Inventory Part\",\"Cup Paper 12oz\",\"Cup 12oz\",\"Tax\",\"Sales\",\"Cost of Goods Sold\",\"Inventory Asset\",-4,21.50,\"Acme Paper\",32.99,2,\"CP-12\",\"20/50CT\"\n" +
        ",\"Not-active\",\"Other Charge\",\"Delivery\",\"Delivery\",\"Non\",\"Sales\",,,,0.00,,30.00,\"\",,\n" +
        ",\"Active\",\"Sales Tax Item\",\"STATE TAX\",\"Sales Tax\",,\"Sales Tax Payable\",,,,0.00,,6%,\"\",,\n";

    public const string QuickBooksOnlineJournal =
        "Pine Hardware\nJournal\n\nDate,Transaction Type,Num,Name,Memo/Description,Account,Debit,Credit\n" +
        "02/10/2025,Invoice,1001,Acme,Shelving,1200 Accounts Receivable (A/R),350.00,\n,,,,Shelving,4000 Sales,,350.00\n,,,,,,$350.00,$350.00\n";

    public const string QuickBooksOnlineBalances =
        "Pine Hardware\nBalance Sheet\n\n,Total\nASSETS,\nBank Accounts,\n1000 Checking,\"1,350.00\"\nTotal Bank Accounts,\"$1,350.00\"\nEquity,\nNet Income,1.00\nTotal Equity,1.00\n";

    public const string OpenInvoicesReport =
        "Open Invoices\n,Date,Transaction Type,Num,Terms,Due Date,Open Balance\nAcme (1),,,,,,\n,11/20/2025,Invoice,1002,Net 30,12/20/2025,150.00\nTotal for Acme,,,,,,$150.00\n";

    public const string BankWithoutHeadings = "\"03/02/2026\",\"-42.10\",\"*\",\"\",\"PURCHASE PUBLIX\"\n\"03/14/2026\",\"1,200.00\",\"*\",\"1042\",\"ACME CORP\"\n";

    public const string BankDebitColumn = "Posting Date,Amount,Type,Description\n3/2/2026,42.10,Debit,PUBLIX\n3/14/2026,1200.00 CR,Credit,ACME\n";

    public const string Statement =
        "My Bank\nAccount ending 6789\n\n" +
        "Date,Description,Money out,Money in,Balance\n" +
        "03/02/2026,COFFEE SHOP,5.00,,1245.00\n" +
        "03/04/2026,\"ACME, INC PAYROLL\",,2500.00,3745.00\n" +
        "2026-03-05,Rent,\"1,200.00\",,2545.00\n" +
        "05.03.2026,Card fee,(2.50),,2542.50\n";

    public const string PayRegisterRows =
        "Payroll Register\nPay period: 12/01/2026 - 12/07/2026\nEmployee,Pay Date,Regular Hours,Regular Pay,Gross Pay,Federal Income Tax,Social Security,Medicare,GA Income Tax,Net Pay\n" +
        "\"Reyes, Dana\",12/11/2026,40.5,\"1,012.50\",\"1,012.50\",-62.00,-62.78,-14.68,-39.00,834.04\nTotals,,40.5,\"1,012.50\",\"1,012.50\",-62.00,-62.78,-14.68,-39.00,834.04\n";

    public const string PayRegisterLines =
        "Employee,Pay Date,Description,Hours,Amount\nDana Reyes,12/11/2026,Regular,40,1000.00\n,,Overtime,2,75.00\n,,Federal Income Tax,,70.00\n,,Social Security Employer,,66.65\n";

    public const string PayRegisterSummary =
        ",Dana Reyes,,,Bo Hale,,\n,Hours,Rate,Amount,Hours,Rate,Amount\nHourly Rate,40,25.00,1000.00,38,20.00,760.00\nTaxes Withheld,,,,,,\n" +
        "Federal Withholding,,,-70.00,,,-40.00\nMedicare Employee,,,-14.50,,,-11.02\nEmployer Taxes,,,,,,\nMedicare,,,14.50,,,11.02\n";

    public const string Amazon =
        "settlement-id\tsettlement-start-date\tsettlement-end-date\tdeposit-date\ttotal-amount\tcurrency\ttransaction-type\torder-id\tamount-type\tamount-description\tamount\tposted-date\tsku\n" +
        "111\t2026-03-01 00:00:00 UTC\t2026-03-14 00:00:00 UTC\t2026-03-16 00:00:00 UTC\t73.50\tUSD\t\t\t\t\t\t\t\n" +
        "111\t\t\t\t\t\tOrder\t113-1\tItemPrice\tPrincipal\t80.00\t2026-03-02 10:00:00 UTC\tMUG-1\n" +
        "111\t\t\t\t\t\tOrder\t113-1\tItemPrice\tShipping\t5.00\t2026-03-02 10:00:00 UTC\tMUG-1\n" +
        "111\t\t\t\t\t\tOrder\t113-1\tItemPrice\tTax\t6.80\t2026-03-02 10:00:00 UTC\tMUG-1\n" +
        "111\t\t\t\t\t\tOrder\t113-1\tItemWithheldTax\tMarketplaceFacilitatorTax-Principal\t-6.80\t2026-03-02 10:00:00 UTC\tMUG-1\n" +
        "111\t\t\t\t\t\tOrder\t113-1\tItemFees\tCommission\t-12.00\t2026-03-02 10:00:00 UTC\tMUG-1\n" +
        "111\t\t\t\t\t\tRefund\t113-2\tItemPrice\tPrincipal\t-10.00\t2026-03-05 10:00:00 UTC\tMUG-1\n" +
        "111\t\t\t\t\t\tServiceFee\t\tother-transaction\tSubscription Fee\t-39.99\t2026-03-10 10:00:00 UTC\t\n";

    public const string Ebay =
        "\"Transaction report\"\n\"Start date\",\"2026-03-01\"\n\n" +
        "\"Transaction creation date\",\"Type\",\"Order number\",\"Item title\",\"Ship to province/region/state\",\"Net amount\",\"Payout date\",\"Payout ID\",\"Item subtotal\",\"Shipping and handling\",\"Seller collected tax\",\"eBay collected tax\",\"Final Value Fee - fixed\",\"Final Value Fee - variable\",\"Gross transaction amount\"\n" +
        "\"Mar 2, 2026\",\"Order\",\"01-1\",\"Blue mug\",\"CA\",\"40.20\",\"Mar 4, 2026\",\"P-9\",\"40.00\",\"5.00\",\"--\",\"3.60\",\"-0.30\",\"-4.50\",\"48.60\"\n" +
        "\"Mar 3, 2026\",\"Refund\",\"01-0\",\"Red mug\",\"NY\",\"-12.00\",\"Mar 4, 2026\",\"P-9\",\"--\",\"--\",\"--\",\"--\",\"--\",\"--\",\"-12.00\"\n" +
        "\"Mar 4, 2026\",\"Payout\",\"--\",\"--\",\"--\",\"-28.20\",\"Mar 4, 2026\",\"P-9\",\"--\",\"--\",\"--\",\"--\",\"--\",\"--\",\"--\"\n";

    public const string Etsy =
        "Date,Type,Title,Info,Currency,Amount,Fees & Taxes,Net,Tax Details\n" +
        "\"March 2, 2026\",Sale,Payment for Order #1,Order #1,USD,$25.00,--,$25.00,--\n" +
        "\"March 2, 2026\",Fee,Transaction fee: Mug,Order #1,USD,--,-$1.63,-$1.63,--\n" +
        "\"March 2, 2026\",Tax,Sales tax paid by buyer,Order #1,USD,--,-$2.00,-$2.00,--\n" +
        "\"March 9, 2026\",Deposit,\"$21.37 sent to your bank account\",,USD,--,--,-$21.37,--\n";

    public const string PayPal =
        "\"Date\",\"Time\",\"TimeZone\",\"Name\",\"Type\",\"Status\",\"Currency\",\"Gross\",\"Fee\",\"Net\",\"Transaction ID\",\"Balance Impact\"\n" +
        "\"03/02/2026\",\"10:00:00\",\"PST\",\"Pat Buyer\",\"Express Checkout Payment\",\"Completed\",\"USD\",\"50.00\",\"-1.95\",\"48.05\",\"T1\",\"Credit\"\n" +
        "\"03/03/2026\",\"10:00:00\",\"PST\",\"Pat Buyer\",\"Payment Refund\",\"Completed\",\"USD\",\"-10.00\",\"0.30\",\"-9.70\",\"T2\",\"Debit\"\n" +
        "\"03/04/2026\",\"10:00:00\",\"PST\",\"\",\"General Withdrawal\",\"Completed\",\"USD\",\"-30.00\",\"0.00\",\"-30.00\",\"T3\",\"Debit\"\n";

    public const string ShopifyPayouts =
        "Transaction Date,Type,Order,Payout Status,Payout Date,Payout ID,Amount,Fee,Net\n" +
        "2026-03-02,charge,#1001,paid,2026-03-04,778,100.00,3.20,96.80\n" +
        "2026-03-03,refund,#1000,paid,2026-03-04,778,-20.00,0.00,-20.00\n" +
        "2026-03-05,charge,#1002,paid,2026-03-07,779,50.00,1.75,48.25\n";

    public const string AmazonOrders =
        "amazon-order-id\tpurchase-date\torder-status\tproduct-name\tsku\tquantity\titem-price\titem-tax\tshipping-price\tship-state\n" +
        "113-1\t2026-03-02T10:00:00+00:00\tShipped\tBlue mug\tMUG-1\t2\t80.00\t6.80\t5.00\tWA\n" +
        "113-2\t2026-03-02T11:00:00+00:00\tCancelled\tBlue mug\tMUG-1\t1\t40.00\t0\t0\tOR\n";

    public const string Settlement =
        "Settlement,Pay date,Net paid,Section,Code,Date,Load,Dispatch,Description,Amount,Loaded miles,Empty miles,Gallons\n" +
        "W10,2026-03-06,450.00,Revenue,RV,0302,L1,01,Trip revenue,\"1,000.00\",500,20.5,\n" +
        "W10,,,Deductions,UF,03/04/2026,L1,01,Fuel 100.5 gals,600.00,,,100.500\n" +
        "W10,,,Deductions,UD,,,,Fuel discount,50.00-,,,\n" +
        "W11,2026-03-13,-30.00,Other,BF,1103,,,Balance forward,(30.00),,,\n";

    /// <summary>A fuel card's export with a title line above the header; made up.</summary>
    public const string FuelCard =
        "Fleet fuel card, transactions\n" +
        "Transaction Date,Unit,Card,Location,Gallons,Total Amount,Transaction #\n" +
        "03/02/2026 06:12,101,****1234,\"Truck stop, Town A\",120.512,\"$457.95\",T1001\n" +
        "03/04/2026,101,****1234,Truck stop B,98.000,372.40,T1002\n" +
        "03/05/2026,900,****9999,Truck stop C,50,190.00,T1003\n" +
        "03/05/2026,101,****1234,Truck stop B,,-12.00,T1004\n";

    /// <summary>A toll account's export by plate; made up.</summary>
    public const string Tolls =
        "Posted Date;Tag;Plaza;Amount\n" +
        "2026-03-03;ABC 1234;Plaza 7;18.50\n" +
        "2026-03-04;ABC1234;Plaza 9;7.25\n";

    public const string OcrWords =
        "level\tpage\tblock\tpar\tline\tword\tleft\ttop\twidth\theight\tconf\ttext\n" +
        "5\t1\t1\t1\t1\t1\t300\t10\t80\t16\t96\tREVENUE\n5\t1\t1\t1\t1\t2\t390\t10\t80\t16\t96\tSECTION\n" +
        "5\t1\t1\t1\t2\t1\t40\t40\t60\t16\t95\tDATE\n5\t1\t1\t1\t2\t2\t120\t40\t60\t16\t95\tLOADED\n5\t1\t1\t1\t2\t3\t640\t40\t60\t16\t95\tOWNER\n" +
        "5\t1\t1\t1\t3\t1\t10\t70\t20\t16\t91.2\tRV\n5\t1\t1\t1\t3\t2\t40\t70\t70\t16\t88\t88000O6\n5\t1\t1\t1\t3\t3\t120\t70\t40\t16\t90\tO713\n" +
        "5\t1\t1\t1\t3\t4\t170\t70\t40\t16\t90\tTRIP\n5\t1\t1\t1\t3\t5\t620\t70\t80\t16\t70\t1,2S4.56\n5\t1\t1\t1\t3\t6\t704\t70\t8\t16\t70\t-\n" +
        "5\t1\t1\t1\t4\t1\t300\t100\t60\t16\t96\tTOTAL\n5\t1\t1\t1\t4\t2\t640\t100\t60\t16\t96\t1,234.56\n";

    public const string SettlementAnswer =
        """{"number":"A1","pay_date":"2026-03-13","period_start":null,"period_end":null,"net_paid":905.00,"carried_forward":-1.5,"totals":{"revenue":1000.00,"reimbursement":null,"deduction":90.00,"wage":null},"lines":[{"section":"revenue","code":"RV","date":"2026-03-09","load":"1","dispatch":"01","description":"Trip","amount":1000.00,"loaded_miles":500,"empty_miles":20.5,"gallons":null},{"section":"deduction","code":"UD","date":null,"load":null,"dispatch":null,"description":"Discount","amount":-10.00,"loaded_miles":null,"empty_miles":null,"gallons":3.25}]}""";

    public const string EtsyOrders =
        "Sale Date,Item Name,Quantity,Price,Discount Amount,Order Shipping,Order Sales Tax,Ship State,Order ID,SKU\n" +
        "03/02/26,Blue mug,1,40.00,0,6.00,3.20,NY,900,MUG-1\n" +
        "03/02/26,Red mug,2,30.00,5.00,6.00,3.20,NY,900,MUG-2\n";

    public const string ShopifyOrders =
        "Name,Created at,Financial Status,Shipping,Taxes,Lineitem quantity,Lineitem name,Lineitem price,Lineitem sku,Shipping Province,Cancelled at\n" +
        "#1001,2026-03-02 09:00:00 -0500,paid,10.00,10.00,2,Blue mug,40.00,MUG-1,CA,\n" +
        "#1001,,,,,1,Red mug,30.00,MUG-2,,\n";

    public const string GiftHistory =
        "Donor,Date,Amount,Description,Reference,In kind,Goods value,Goods description\r\n" +
        "Pat Lee,2026-02-14,250.00,Spring appeal,1001,,,\r\n" +
        "pat lee,03/01/2026,,Two laptops,,Yes,,\r\n" +
        "Pat Lee,2025-12-20,\"1,200.00\",Gala,,No,150.00,Dinner for two\r\n";

    public const string AuditRequests =
        "Request,Assigned to,Due date,Comments\r\n" +
        "Bank reconciliations,Pat,2026-01-15,All accounts\r\n" +
        "AR aging,Sam,01/31/2026,\"As of 12/31, with \"\"credits\"\"\"\r\n" +
        "Loan statements,,,\r\n";

    public const string Returns =
        "return-date,order-id,sku,quantity,detailed-disposition,reason\n" +
        "2026-03-12,113-1,MUG-1,1,SELLABLE,UNWANTED_ITEM\n" +
        "2026-03-13,113-1,MUG-1,1,DAMAGED,DEFECTIVE\n";

    public const string VendorFile =
        "Parts Supply Co,,,,,,\n" +
        "Item No,UPC,Description,Qty Shipped,UOM,Unit Price,Extended\n" +
        "MG-1,036000291452,\"Mug, blue\",2,CS,24.125,48.25\n" +
        "BW-2,36000291452,Bowl,1.234,EA,\"$1,234.50\",\"(12,00)\"\n" +
        "PL-3,1.23E+11,Plate,0,EA,3,\n" +
        "Total,,,,,,96.50\n";

    public const string VendorInvoice = """
        Paper Co
        12 Mill Road, Springfield IL 62701

        INVOICE
        Invoice number: INV-2026-0042
        Invoice date: March 3, 2026
        Due date: 04/02/2026
        Your PO: PO-1004

        SKU      Description              Qty   Unit price   Amount
        PP-500   Copy paper, 500 sheets   10    4.25         42.50
        TN-12    Toner cartridge          2     61.00        122.00
        Shipping                                              8.00
        Subtotal                                            172.50
        Sales tax                                            10.35
        Total due                                          $182.85
        """;

    public const string Receipt = """
        CORNER CAFE
        123 Main St
        03/05/2026 08:14
        Latte            4.50
        Muffin           3.25
        Subtotal         7.75
        Tax              0.62
        TOTAL            8.37
        VISA ****1234
        """;

    public const string ClaudeAnswer = """
        {"party": "Paper Co", "number": "INV-2026-0042", "date": "2026-03-03", "due_date": "2026-04-02", "order_reference": "PO-1004",
         "subtotal": 164.50, "tax": 10.35, "shipping": 8.00, "total": 182.85,
         "lines": [{"sku": "PP-500", "description": "Copy paper", "quantity": 10, "unit_price": 4.25, "amount": 42.50},
                   {"sku": "TN-12", "description": "Toner", "quantity": 2, "unit_price": 61.00, "amount": 122.00}]}
        """;

    public const string CheckAnswer = """
        {"payer": "Ana Lopez", "payer_address": "1 Elm St, Springfield IL 62704", "check_number": "1042", "date": "2026-12-01",
         "amount_figures": 1234.56, "amount_words": "One thousand two hundred thirty-four and 56/100 dollars", "memo": "Invoice 1007",
         "bank_name": "First Bank", "routing_number": "⑆021000021⑆", "account_number": "987654321012⑈"}
        """;

    public const string CheckPage = """
        {"side": "front", "checks": [
         {"payer": "Ana Lopez", "payer_address": "1 Elm St, Springfield IL 62704", "check_number": "1042", "date": "2026-12-01",
          "amount_figures": 1234.56, "amount_words": "One thousand two hundred thirty-four and 56/100", "memo": "Invoice 1007",
          "bank_name": "First Bank", "routing_number": "⑆021000021⑆", "account_number": "987654321012⑈", "box": {"left": 30, "top": 40, "width": 940, "height": 430}},
         {"payer": "Ben Ortiz", "payer_address": "", "check_number": "2001", "date": "2026-12-02", "amount_figures": 250, "amount_words": "Two hundred fifty and 00/100",
          "memo": "", "bank_name": "", "routing_number": "", "account_number": "", "box": {"left": 30, "top": 520, "width": 940, "height": 430}}]}
        """;

    public const string MicrLine = "⑈001042⑈ ⑆021000021⑆ 987654321012⑈\nC1001C A011000015A 12-345-6789C 0042 B0000012550B";

    // Printed text then (from the middle on) a MICR reading, as the check-text target splits it.
    public const string CheckText = """
        JOHN Q PUBLIC 1001
        123 Main Street
        Springfield, IL 62704
        Date 12/01/2026
        PAY TO THE ORDER OF Acme Supplies $ 150.00
        One hundred fifty and 00/100 DOLLARS
        First National Bank
        MEMO Invoice No. 1043
        For deposit only Endorse here
        A021000021A 987654321012C 1001
        """;

    public const string CheckWords = "Twelve hundred thirty-four dollars and fifty-six cents; One million and 05/100; Seventy-five and xx/100 ****";

    public const string Passkey = "eyJ0eXBlIjoid2ViYXV0aG4uY3JlYXRlIiwiY2hhbGxlbmdlIjoiYyIsIm9yaWdpbiI6Imh0dHBzOi8vYi50ZXN0In0|u6Ya3F6kq0mF3yFQkM0Z8tF9hC4bq2yq9m3o1cV0aQdFAAAAAQAAAAAAAAAAAAAAAAAAAAAABAECAwQ|MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE";

    // A passkey as a password manager in the browser posts it (2026-12-17): client data, then the attestation object
    // alone ("none", a P-256 key at the curve's base point).
    public const string PasskeyAttestation = "eyJ0eXBlIjoid2ViYXV0aG4uY3JlYXRlIiwiY2hhbGxlbmdlIjoiYyIsIm9yaWdpbiI6Imh0dHBzOi8vYi50ZXN0In0|o2NmbXRkbm9uZWdhdHRTdG10oGhhdXRoRGF0YViIroaeGhkHwD3gt8FyPkXLVpIvmpVceNrTgceN_2UPKSJFAAAAAAAAAAAAAAAAAAAAAAAAAAAABAECAwSlAQIDJiABIVggaxfR8uEsQkf4vOblY6RA8ncDfYEt6zOg9KE5RdiYwpYiWCBP40Li_hp_m47n60p8D54WK84zV2sxXs7LtkBoN79R9Q";

    public const string TopBarFile = """
        {"format":"openbook-top-bar","version":1,"pages":[{"path":"/customers/center","name":"Customers"},{"path":"/reports/sales-by-state","name":null},{"path":"/sales"}]}
        """;

    public const string MicrosoftToken = """
        {"token_type":"Bearer","expires_in":3599,"access_token":"EwB4A8l6","refresh_token":"M.C5_BAY","error":"invalid_grant","error_description":"AADSTS70008: Expired.",
         "id_token":"eyJhbGciOiJub25lIn0.eyJwcmVmZXJyZWRfdXNlcm5hbWUiOiJib29rc0BzdHVkaW8uZXhhbXBsZSJ9.c2ln"}
        """;

    public const string BillMessage = """
        From: Ana <ana@paper.example>
        To: bills@studio.example
        Subject: Invoice 1042
        MIME-Version: 1.0
        Content-Type: multipart/mixed; boundary="b"

        --b
        Content-Type: text/plain

        Attached.
        --b
        Content-Type: application/pdf; name="../Invoice 1042.pdf"
        Content-Disposition: attachment; filename="../Invoice 1042.pdf"
        Content-Transfer-Encoding: base64

        JVBERi0xLjQ=
        --b--
        """;

    public const string Plaid = """
        {"accounts":[{"account_id":"a1","name":"Plaid Checking","mask":"0000","type":"depository","subtype":"checking",
          "balances":{"available":100.5,"current":110,"iso_currency_code":"USD"}},
          {"account_id":"a2","name":"Plaid Credit Card","mask":"3333","type":"credit","balances":{"current":410.25,"iso_currency_code":"USD"}}],
         "transactions":[{"transaction_id":"t1","account_id":"a1","amount":45.2,"date":"2026-01-05","name":"AMZN MKTP US*2K4","merchant_name":"Amazon","pending":false},
          {"transaction_id":"t2","account_id":"a2","amount":-300,"date":"2026-01-20","name":"PAYMENT THANK YOU","pending":true}],
         "total_transactions":2,"error_code":"ITEM_LOGIN_REQUIRED","error_type":"ITEM_ERROR","display_message":null}
        """;

    public const string PayPalOrder = """
        {"id":"5O190127TN364715T","status":"COMPLETED","links":[{"href":"https://www.sandbox.paypal.com/checkoutnow?token=5O190127TN364715T","rel":"payer-action","method":"GET"}],
         "purchase_units":[{"reference_id":"inv","amount":{"currency_code":"USD","value":"300.00"},
           "payments":{"captures":[{"id":"3C679366HH908993F","status":"COMPLETED","amount":{"currency_code":"USD","value":"300.00"}}]}}]}
        """;

    public const string PayPalEvent = """
        {"id":"WH-58D329510W468432D","event_type":"PAYMENT.CAPTURE.REFUNDED","resource":{"id":"1Y107995YT783435V","status":"COMPLETED",
          "amount":{"currency_code":"USD","value":"50.00"},"seller_payable_breakdown":{"total_refunded_amount":{"currency_code":"USD","value":"50.00"}},
          "supplementary_data":{"related_ids":{"order_id":"5O190127TN364715T"}},"disputed_transactions":[{"seller_transaction_id":"3C679366HH908993F"}],
          "links":[{"rel":"up","href":"https://api.paypal.com/v2/payments/captures/3C679366HH908993F"}]},
         "name":"UNPROCESSABLE_ENTITY","details":[{"issue":"INSTRUMENT_DECLINED","description":"The instrument presented was declined."}]}
        """;

    public const string PayPalRefund = """
        {"id":"1JU08902781691411","status":"COMPLETED","custom_id":"obr-1","amount":{"currency_code":"USD","value":"50.00"},
         "purchase_units":[{"payments":{"captures":[{"id":"3C679366HH908993F"}],"refunds":[{"id":"1JU08902781691411","status":"COMPLETED","custom_id":"obr-1"}]}}]}
        """;

    public const string SquareRefund = """
        {"refund":{"id":"rf1","status":"PENDING","payment_id":"pay1","reason":"Ordered twice (obr-1)","amount_money":{"amount":5000,"currency":"USD"}},
         "payment":{"id":"pay1","refund_ids":["rf1","rf2"]}}
        """;

    public const string StripeRefund = """
        {"id":"re_1","object":"refund","status":"succeeded","amount":5000,"metadata":{"openbook_refund":"obr-1"},
         "data":[{"id":"re_1","status":"succeeded","metadata":{"openbook_refund":"obr-1"}},{"id":"re_2","status":"failed","metadata":{}}]}
        """;

    public const string StripeCharge = """
        {"id":"pi_1","object":"payment_intent","status":"succeeded","amount_received":30000,"metadata":{"openbook_charge":"obc-1"},
         "last_payment_error":{"type":"card_error","code":"card_declined","message":"Your card was declined."},
         "error":{"type":"card_error","code":"authentication_required","message":"This payment needs the customer.","payment_intent":{"id":"pi_1","status":"requires_payment_method"}},
         "data":[{"id":"pi_1","status":"requires_action","metadata":{"openbook_charge":"obc-1"}}]}
        """;

    public const string StripeSetup = """
        {"id":"cs_1","object":"checkout.session","mode":"setup","status":"complete","url":"https://checkout.stripe.com/c/pay/cs_1","customer":"cus_1",
         "setup_intent":{"id":"seti_1","status":"succeeded","customer":"cus_1","payment_method":{"id":"pm_1","card":{"brand":"visa","last4":"4242","exp_month":8,"exp_year":2030}}}}
        """;

    public const string TwilioMessage = """
        {"account_sid":"ACxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx","body":"Invoice 1001: https://books.example.com/view/obd_x","direction":"outbound-api",
         "error_code":null,"num_segments":"1","sid":"SM0123456789abcdef0123456789abcdef","status":"queued","to":"+15550102030","price":null}
        """;

    public const string TwilioError = """
        {"code":21610,"message":"Attempt to send to unsubscribed recipient","more_info":"https://www.twilio.com/docs/errors/21610","status":400}
        """;

    public const string PhoneNumber = "+44 (0)20 7946-0000 · 00353 1 555 0100 · 555.010.2030";

    public const string SquareOrder = """
        {"order":{"id":"ord1","state":"COMPLETED","total_money":{"amount":30000,"currency":"USD"},"net_amount_due_money":{"amount":0,"currency":"USD"},
          "tenders":[{"id":"t1","payment_id":"pay1","type":"CARD","amount_money":{"amount":30000,"currency":"USD"}}]}}
        """;

    public const string SquareEvent = """
        {"merchant_id":"M1","type":"payment.updated","event_id":"e1","data":{"type":"payment","id":"pay1","object":{"payment":{"id":"pay1","order_id":"ord1",
          "status":"COMPLETED","total_money":{"amount":30000,"currency":"USD"}},"refund":{"id":"r1","payment_id":"pay1","status":"COMPLETED","amount_money":{"amount":500}},
          "dispute":{"dispute_id":"d1","reason":"NOT_AS_DESCRIBED","amount_money":{"amount":30000},"disputed_payment":{"payment_id":"pay1"}}}},
         "errors":[{"category":"INVALID_REQUEST_ERROR","code":"NOT_FOUND","detail":"Not found."}]}
        """;

    public const string SimpleFin = """
        {"errors": [], "accounts": [
          {"org": {"domain": "bank.example", "name": "Example Bank"}, "id": "ACT-1", "name": "Checking", "currency": "USD",
           "balance": "1254.80", "available-balance": "1254.80", "balance-date": 1772366400,
           "transactions": [
             {"id": "T-1", "posted": 1772366400, "amount": "-45.20", "description": "AMZN MKTP", "payee": "Amazon", "memo": "Office"},
             {"id": "T-2", "posted": 0, "transacted_at": 1772452800, "amount": "2500.00", "description": "ACME PAYROLL", "pending": true}
           ]}
        ]}
        """;

    public const string Manifest = """
        {"version": "0.14.0", "url": "https://github.com/TronMach/openbook/releases/download/v0.14.0/OpenBook-Setup-0.14.0.exe",
         "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "size": 123456789, "minimumVersion": "0.9.0",
         "notes": "https://github.com/TronMach/openbook/releases/tag/v0.14.0", "published": "2026-11-12T10:00:00Z", "signature": "AAAA"}
        """;

    public const string ReportQuery = "preset=Custom&from=2026-01-01&to=2026-12-31&basis=Cash&asOf=2026-06-30&compare=Months&accountId=00000000-0000-0000-0000-000000000001&columns=date,type,number,name,memo,account,amount&groupBy=account&accounts=1000,4000&min=10&max=5000&detail=true&weeks=13&year=2026";

    public const string Address = "Acme Inc\nAttn: Accounts Payable\n1 Main St, Suite 200\nSpringfield, IL 62701-1234\nUSA";

    public const string Lots = "A-1 x 3; B-2 x 2";

    public const string Emails = "ap@acme.test, \"Pat Lee\" <pat@acme.test>; billing@north.example";

    public const string TailscaleStatus = """
        {"Version":"1.90.0","BackendState":"Running","Self":{"DNSName":"openbook.tail1234.ts.net.","HostName":"OFFICE-PC","TailscaleIPs":["100.101.102.103","fd7a:115c:a1e0::1"]},
         "CertDomains":["openbook.tail1234.ts.net"],"CurrentTailnet":{"Name":"office@example.com","MagicDNSSuffix":"tail1234.ts.net"},"MagicDNSSuffix":"tail1234.ts.net"}
        """;

    public const string TailscaleServe = """
        {"TCP":{"443":{"HTTPS":true},"8443":{"HTTPS":true}},
         "Web":{"openbook.tail1234.ts.net:443":{"Handlers":{"/":{"Proxy":"http://127.0.0.1:5190"}}},"openbook.tail1234.ts.net:8443":{"Handlers":{"/":{"Proxy":"http://127.0.0.1:8081"}}}},
         "AllowFunnel":{"openbook.tail1234.ts.net:8443":true}}
        """;

    public const string CloudflareDomains = """
        {"success":true,"errors":[],"messages":[],"result_info":{"page":1,"per_page":50,"total_pages":1},
         "result":[{"id":"abcdefabcdefabcdefabcdefabcdefab","name":"example.com","status":"active","type":"CNAME","content":"x.cfargotunnel.com","account":{"id":"0123456789abcdef0123456789abcdef","name":"Office"}}]}
        """;

    public const string CloudflareTunnel = """
        {"success":false,"errors":[{"code":1003,"message":"Invalid"}],"result":{"id":"4c36379e-f18b-443f-a296-fa9349aaf277","status":"healthy","deleted_at":null,"token":"ZXlKaElqb2lkR2hsSUd0bGVTQnZa"},"access_token":"abc","openBook":"me","port":"public"}
        """;

    public const string CloudflareCallback = "GET /callback?code=abc&state=state HTTP/1.1";

    // The token block is {"zoneID":"abcdef…","accountID":"0123…","apiToken":"token","endpoint":""}.
    public const string CloudflaredSignIn = """
        -----BEGIN PRIVATE KEY-----
        MC4CAQAwBQYDK2VwBCIEIA==
        -----END PRIVATE KEY-----
        -----BEGIN ARGO TUNNEL TOKEN-----
        eyJ6b25lSUQiOiJhYmNkZWZhYmNkZWZhYmNkZWZhYmNkZWZhYmNkZWZhYiIsImFjY291bnRJRCI6IjAxMjM0NTY3ODlhYmNkZWYwMTIzNDU2Nzg5YWJjZGVmIiwiYXBpVG9rZW4iOiJ0b2tlbiIsImVuZHBvaW50IjoiIn0=
        -----END ARGO TUNNEL TOKEN-----
        """;

    public const string CloudflaredCredentials = """
        {"AccountTag":"0123456789abcdef0123456789abcdef","TunnelSecret":"c2VjcmV0","TunnelID":"4c36379e-f18b-443f-a296-fa9349aaf277","Endpoint":""}
        """;

    public const string CloudflaredOutput = """
        2026-12-16T10:00:00Z INF Please open the following URL and log in with your Cloudflare account:
        https://dash.cloudflare.com/argotunnel?aud=&callback=https%3A%2F%2Flogin.cloudflareaccess.org%2Fxyz
        2026-12-16T10:00:01Z INF Added CNAME pay.example.com which will route to this tunnel tunnelID=4c36379e-f18b-443f-a296-fa9349aaf277
        books.example.com is already configured to route to your tunnel
        2026-12-16T10:00:02Z ERR Failed to add route: code: 1003, reason: An A, AAAA, or CNAME record with that host already exists.
        https://Example.com/
        """;

    public const string TrustedNetworks = "192.168.1.0/24\n10.0.0.5, 172.16.0.0/12; fd00::/8\n2001:db8::1/64 100.64.0.0/10";

    /// <summary>A note and a large file's manifest from <c>share-probe</c>, read from a folder another computer writes.</summary>
    public const string ShareProbeNote = """{"name":"B","seq":12,"writtenUtc":"2026-12-17T23:59:01.25+00:00","deleted":[{"seq":7,"utc":"2026-12-17T23:59:01.3+00:00"}]}""";

    public const string ShareProbeManifest = """{"name":"B","seq":3,"size":1048576,"sha256":"00ff","renamedUtc":"2026-12-17T23:59:01Z"}""";
}
