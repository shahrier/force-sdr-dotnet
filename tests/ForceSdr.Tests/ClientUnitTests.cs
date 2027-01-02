using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using ForceSdr.Client;
using ForceSdr.Collections;
using ForceSdr.Convert;
using ForceSdr.Registry;
using ForceSdr.Resolve;
using Xunit;

namespace ForceSdr.Tests;

public sealed class ClientUnitTests
{
    private sealed class CapturedRequest
    {
        public required Uri Uri { get; init; }
        public required HttpMethod Method { get; init; }
        public required string? SoapAction { get; init; }
        public required string Body { get; init; }
    }

    private sealed class MockHttpMessageHandler(Func<CapturedRequest, int, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        private readonly Lock _requestsLock = new();
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            string? soapAction = request.Headers.TryGetValues("SOAPAction", out IEnumerable<string>? values)
                ? string.Join(",", values)
                : null;

            var captured = new CapturedRequest
            {
                Uri = request.RequestUri!,
                Method = request.Method,
                SoapAction = soapAction,
                Body = body
            };
            int count;
            lock (_requestsLock)
            {
                Requests.Add(captured);
                count = Requests.Count;
            }

            return await responder(captured, count, cancellationToken).ConfigureAwait(false);
        }
    }

    private static HttpResponseMessage SoapResponse(string innerXml, HttpStatusCode status = HttpStatusCode.OK)
    {
        string xml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<soapenv:Envelope xmlns:soapenv=\"http://schemas.xmlsoap.org/soap/envelope/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<soapenv:Body>" + innerXml + "</soapenv:Body></soapenv:Envelope>";
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(xml, Encoding.UTF8, "text/xml")
        };
    }

    private static string MakeJwtToken()
    {
        string header = Base64Url("""{"alg":"RS256","typ":"JWT"}""");
        string payload = Base64Url("""{"sub":"005000000000001"}""");
        return $"{header}.{payload}.sig";
    }

    private static string Base64Url(string text) =>
        System.Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    [Fact]
    public async Task ListMetadataAsync_BatchesQueriesInChunksOfThreeAndParsesFileProperties()
    {
        var handler = new MockHttpMessageHandler((req, _, _) =>
        {
            string body = req.Body.Contains("<type>ApexClass</type>", StringComparison.Ordinal)
                ? """
                  <listMetadataResponse xmlns="http://soap.sforce.com/2006/04/metadata">
                    <result>
                      <createdById>005A</createdById>
                      <createdByName>Admin</createdByName>
                      <createdDate>2026-01-01T00:00:00.000Z</createdDate>
                      <fileName>classes/One.cls</fileName>
                      <fullName>One</fullName>
                      <id>01pA</id>
                      <lastModifiedById>005A</lastModifiedById>
                      <lastModifiedByName>Admin</lastModifiedByName>
                      <lastModifiedDate>2026-01-02T00:00:00.000Z</lastModifiedDate>
                      <manageableState>unmanaged</manageableState>
                      <type>ApexClass</type>
                    </result>
                    <result xsi:nil="true"/>
                  </listMetadataResponse>
                  """
                : """
                  <listMetadataResponse xmlns="http://soap.sforce.com/2006/04/metadata">
                    <result>
                      <createdById>005A</createdById>
                      <createdByName>Admin</createdByName>
                      <createdDate>2026-01-01T00:00:00.000Z</createdDate>
                      <fileName>reports/Ops/Daily.report</fileName>
                      <fullName>Ops/Daily</fullName>
                      <id>00OA</id>
                      <lastModifiedById>005A</lastModifiedById>
                      <lastModifiedByName>Admin</lastModifiedByName>
                      <lastModifiedDate>2026-01-03T00:00:00.000Z</lastModifiedDate>
                      <type>Report</type>
                    </result>
                  </listMetadataResponse>
                  """;
            return Task.FromResult(SoapResponse(body));
        });

        var connection = new StaticMetadataConnection(
            new Uri("https://example.my.salesforce.com"),
            "00D_SESSION_TOKEN",
            apiVersion: "68.0",
            callOptionsClient: "force-sdr-tests");
        using var http = new HttpClient(handler);
        using var client = new MetadataApiClient(connection, http);

        ListMetadataQuery[] queries =
        [
            new("ApexClass"),
            new("ApexTrigger"),
            new("Report", Folder: "Ops"),
            new("Dashboard", Folder: "Exec"),
            new("Flow")
        ];

        IReadOnlyList<FileProperties> results = await client.ListMetadataAsync(queries);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(2, results.Count);
        Assert.Equal("One", results[0].FullName);
        Assert.Equal("unmanaged", results[0].ManageableState);
        Assert.Equal("Ops/Daily", results[1].FullName);

        // Verify envelope, SOAPAction, endpoint, CallOptions, and <folder> before <type>
        CapturedRequest first = handler.Requests.Single(r => r.Body.Contains("<type>ApexClass</type>", StringComparison.Ordinal));
        Assert.Equal("https://example.my.salesforce.com/services/Soap/m/68.0", first.Uri.ToString());
        Assert.Equal("\"\"", first.SoapAction);
        Assert.Contains("force-sdr-tests", first.Body, StringComparison.Ordinal);

        XDocument doc1 = XDocument.Parse(first.Body);
        XElement listEl1 = doc1.Descendants().First(e => e.Name.LocalName == "listMetadata");
        List<XElement> qEls1 = listEl1.Elements().Where(e => e.Name.LocalName == "queries").ToList();
        Assert.Equal(3, qEls1.Count);
        Assert.Equal(["folder", "type"], qEls1[2].Elements().Select(e => e.Name.LocalName).ToArray());

        CapturedRequest second = handler.Requests.Single(r => r.Body.Contains("<type>Flow</type>", StringComparison.Ordinal));
        XDocument doc2 = XDocument.Parse(second.Body);
        XElement listEl2 = doc2.Descendants().First(e => e.Name.LocalName == "listMetadata");
        Assert.Equal(2, listEl2.Elements().Count(e => e.Name.LocalName == "queries"));
    }

    [Fact]
    public async Task DeployAsync_ConvertsComponentSetEmitsAlphabeticalOptionsAndPollsToCompletion()
    {
        var handler = new MockHttpMessageHandler((_, callIndex, _) =>
        {
            string xml = callIndex switch
            {
                1 => """
                     <deployResponse xmlns="http://soap.sforce.com/2006/04/metadata">
                       <result>
                         <done>false</done>
                         <id>0Af000000000001</id>
                         <state>Queued</state>
                       </result>
                     </deployResponse>
                     """,
                2 => """
                     <checkDeployStatusResponse xmlns="http://soap.sforce.com/2006/04/metadata">
                       <result>
                         <checkOnly>true</checkOnly>
                         <createdBy>005A</createdBy>
                         <createdByName>Admin</createdByName>
                         <createdDate>2026-01-01T00:00:00.000Z</createdDate>
                         <done>false</done>
                         <id>0Af000000000001</id>
                         <ignoreWarnings>false</ignoreWarnings>
                         <numberComponentErrors>0</numberComponentErrors>
                         <numberComponentsDeployed>0</numberComponentsDeployed>
                         <numberComponentsTotal>1</numberComponentsTotal>
                         <numberTestErrors>0</numberTestErrors>
                         <numberTestsCompleted>0</numberTestsCompleted>
                         <numberTestsTotal>1</numberTestsTotal>
                         <rollbackOnError>true</rollbackOnError>
                         <runTestsEnabled>true</runTestsEnabled>
                         <status>InProgress</status>
                         <success>false</success>
                       </result>
                     </checkDeployStatusResponse>
                     """,
                _ => """
                     <checkDeployStatusResponse xmlns="http://soap.sforce.com/2006/04/metadata">
                       <result>
                         <checkOnly>true</checkOnly>
                         <createdBy>005A</createdBy>
                         <createdByName>Admin</createdByName>
                         <createdDate>2026-01-01T00:00:00.000Z</createdDate>
                         <done>true</done>
                         <id>0Af000000000001</id>
                         <ignoreWarnings>false</ignoreWarnings>
                         <numberComponentErrors>0</numberComponentErrors>
                         <numberComponentsDeployed>1</numberComponentsDeployed>
                         <numberComponentsTotal>1</numberComponentsTotal>
                         <numberTestErrors>1</numberTestErrors>
                         <numberTestsCompleted>2</numberTestsCompleted>
                         <numberTestsTotal>2</numberTestsTotal>
                         <rollbackOnError>true</rollbackOnError>
                         <runTestsEnabled>true</runTestsEnabled>
                         <status>Succeeded</status>
                         <success>true</success>
                         <details>
                           <componentSuccesses>
                             <changed>true</changed>
                             <componentType>ApexClass</componentType>
                             <created>false</created>
                             <createdDate>2026-01-01T00:00:01.000Z</createdDate>
                             <deleted>false</deleted>
                             <fileName>classes/Demo.cls</fileName>
                             <fullName>Demo</fullName>
                             <success>true</success>
                           </componentSuccesses>
                           <runTestResult>
                             <numFailures>1</numFailures>
                             <numTestsRun>2</numTestsRun>
                             <totalTime>123.5</totalTime>
                             <codeCoverage>
                               <id>01p1</id>
                               <name>Demo</name>
                               <numLocations>10</numLocations>
                               <numLocationsNotCovered>2</numLocationsNotCovered>
                               <type>Class</type>
                               <locationsNotCovered>
                                 <column>4</column>
                                 <line>9</line>
                                 <numExecutions>0</numExecutions>
                                 <time>0</time>
                               </locationsNotCovered>
                             </codeCoverage>
                             <failures>
                               <id>01p2</id>
                               <message>System.AssertException</message>
                               <methodName>testFail</methodName>
                               <name>DemoTest</name>
                               <packageName>DemoTest</packageName>
                               <stackTrace>Class.DemoTest.testFail: line 12</stackTrace>
                               <time>55.2</time>
                               <type>Class</type>
                             </failures>
                             <successes>
                               <id>01p2</id>
                               <methodName>testPass</methodName>
                               <name>DemoTest</name>
                               <time>68.3</time>
                             </successes>
                           </runTestResult>
                         </details>
                       </result>
                     </checkDeployStatusResponse>
                     """
            };
            return Task.FromResult(SoapResponse(xml));
        });

        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/classes/Demo.cls"] = "public class Demo {}",
            ["/src/classes/Demo.cls-meta.xml"] = "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>"
        });
        var registry = new RegistryAccess();
        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/src"],
            Tree = tree,
            Registry = registry,
            UseFsForceIgnore = false
        });

        var connection = new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "TOKEN");
        using var http = new HttpClient(handler);
        using var client = new MetadataApiClient(connection, http, registry);

        var reported = new List<RequestStatus>();
        var progress = new SyncProgress<DeployStatus>(s => reported.Add(s.Status));
        var polling = new PollingOptions { PollInterval = TimeSpan.FromMilliseconds(1), Timeout = TimeSpan.FromSeconds(5) };

        DeployOperationResult result = await client.DeployAsync(
            set,
            new DeployOptions
            {
                TestLevel = TestLevel.RunSpecifiedTests,
                SinglePackage = true,
                RunTests = ["DemoTest", "OtherTest"],
                RollbackOnError = true,
                CheckOnly = true,
                AllowMissingFiles = false,
                IgnoreWarnings = false
            },
            progress,
            polling);

        Assert.True(result.Status.Done);
        Assert.Equal(RequestStatus.Succeeded, result.Status.Status);
        Assert.Equal([RequestStatus.InProgress, RequestStatus.Succeeded], reported);
        Assert.NotNull(result.Status.Details?.RunTestResult);
        Assert.Equal(1, result.Status.Details.RunTestResult.NumFailures);
        Assert.Equal(2, result.Status.Details.RunTestResult.NumTestsRun);
        Assert.Single(result.Status.Details.RunTestResult.CodeCoverage);
        Assert.Single(result.Status.Details.RunTestResult.CodeCoverage[0].LocationsNotCovered);
        Assert.Single(result.Status.Details.RunTestResult.Failures);
        Assert.Single(result.Status.Details.RunTestResult.Successes);

        // Verify strict alphabetical WSDL sequence order inside <DeployOptions>
        XDocument deployDoc = XDocument.Parse(handler.Requests[0].Body);
        XElement optsEl = deployDoc.Descendants().First(e => e.Name.LocalName == "DeployOptions");
        string[] actualOrder = optsEl.Elements().Select(e => e.Name.LocalName).ToArray();
        Assert.Equal(
            ["allowMissingFiles", "checkOnly", "ignoreWarnings", "rollbackOnError", "runTests", "runTests", "singlePackage", "testLevel"],
            actualOrder);

        // Verify base64 ZipFile is a valid MDAPI zip with package.xml and Demo.cls
        string zipB64 = deployDoc.Descendants().First(e => e.Name.LocalName == "ZipFile").Value;
        using var ms = new MemoryStream(System.Convert.FromBase64String(zipB64));
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("package.xml"));
        Assert.NotNull(zip.GetEntry("classes/Demo.cls"));
    }

    [Fact]
    public void DeployDiagnosticParser_MatchesUpstreamLwcAuraAndDefaultFormatting()
    {
        var registry = new RegistryAccess();
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/src/lwc/myCard/myCard.js"] = "export default class MyCard {}",
            ["/src/lwc/myCard/myCard.js-meta.xml"] = "<LightningComponentBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion></LightningComponentBundle>",
            ["/src/aura/myAura/myAura.cmp"] = "<aura:component/>",
            ["/src/aura/myAura/myAura.cmp-meta.xml"] = "<AuraDefinitionBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion></AuraDefinitionBundle>",
            ["/src/classes/Bad.cls"] = "public class Bad {}",
            ["/src/classes/Bad.cls-meta.xml"] = "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>"
        });
        var resolver = new MetadataResolver(registry, tree, useFsForceIgnore: false);
        SourceComponent lwc = Assert.Single(resolver.GetComponentsFromPath("/src/lwc/myCard"));
        SourceComponent aura = Assert.Single(resolver.GetComponentsFromPath("/src/aura/myAura"));
        SourceComponent cls = Assert.Single(resolver.GetComponentsFromPath("/src/classes/Bad.cls"));

        ComponentDiagnostic lwcDiag = DeployDiagnosticParser.Parse(lwc, new DeployMessage(
            Changed: false, ColumnNumber: null, ComponentType: "LightningComponentBundle", Created: false,
            CreatedDate: "", Deleted: false, FileName: "lwc/myCard/myCard.js", FullName: "myCard",
            Id: null, LineNumber: null, Problem: "[Line: 12, Col: 4] Unexpected token", ProblemType: "Error", Success: false));
        Assert.Equal(12, lwcDiag.LineNumber);
        Assert.Equal(4, lwcDiag.ColumnNumber);
        Assert.Equal("Unexpected token (12:4)", lwcDiag.Error);
        Assert.Equal("/src/lwc/myCard/myCard.js", lwcDiag.FilePath?.Replace('\\', '/'));

        ComponentDiagnostic auraDiag = DeployDiagnosticParser.Parse(aura, new DeployMessage(
            Changed: false, ColumnNumber: null, ComponentType: "AuraDefinitionBundle", Created: false,
            CreatedDate: "", Deleted: false, FileName: "aura/myAura/myAura.cmp", FullName: "myAura",
            Id: null, LineNumber: null, Problem: "Invalid markup at 8, 15", ProblemType: "Error", Success: false));
        Assert.Equal(8, auraDiag.LineNumber);
        Assert.Equal(15, auraDiag.ColumnNumber);
        Assert.Equal("Invalid markup at 8, 15 (8:15)", auraDiag.Error);
        Assert.Equal("/src/aura/myAura/myAura.cmp", auraDiag.FilePath?.Replace('\\', '/'));

        ComponentDiagnostic clsDiag = DeployDiagnosticParser.Parse(cls, new DeployMessage(
            Changed: false, ColumnNumber: 7, ComponentType: "ApexClass", Created: false,
            CreatedDate: "", Deleted: false, FileName: "classes/Bad.cls", FullName: "Bad",
            Id: null, LineNumber: 3, Problem: "Missing semicolon", ProblemType: "Error", Success: false));
        Assert.Equal(3, clsDiag.LineNumber);
        Assert.Equal(7, clsDiag.ColumnNumber);
        Assert.Equal("Missing semicolon (3:7)", clsDiag.Error);
        Assert.Equal("/src/classes/Bad.cls", clsDiag.FilePath?.Replace('\\', '/'));
    }

    [Fact]
    public async Task CancelDeployAndDeployRecentValidation_SendExpectedSoapBodies()
    {
        var handler = new MockHttpMessageHandler((_, callIndex, _) =>
        {
            string xml = callIndex == 1
                ? """<cancelDeployResponse xmlns="http://soap.sforce.com/2006/04/metadata"><result><done>false</done><id>0Af123</id></result></cancelDeployResponse>"""
                : """<deployRecentValidationResponse xmlns="http://soap.sforce.com/2006/04/metadata"><result>0Af999</result></deployRecentValidationResponse>""";
            return Task.FromResult(SoapResponse(xml));
        });

        using var http = new HttpClient(handler);
        using var client = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "TOKEN"), http);

        CancelDeployResult cancel = await client.CancelDeployAsync("0Af123");
        string quickDeployId = await client.DeployRecentValidationAsync("0AfVAL");

        Assert.Equal("0Af123", cancel.Id);
        Assert.False(cancel.Done);
        Assert.Equal("0Af999", quickDeployId);
        Assert.Contains("<id>0Af123</id>", handler.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("<validationId>0AfVAL</validationId>", handler.Requests[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetrieveToDirectoryAsync_ConvertsRetrievedMdapiZipToSourceFormat()
    {
        byte[] mdapiZip;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteZipText(zip, "unpackaged/classes/Hello.cls", "public class Hello {}");
                WriteZipText(zip, "unpackaged/classes/Hello.cls-meta.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?><ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>");
                WriteZipText(zip, "unpackaged/package.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Package xmlns=\"http://soap.sforce.com/2006/04/metadata\"><types><members>Hello</members><name>ApexClass</name></types><version>68.0</version></Package>");
            }

            mdapiZip = ms.ToArray();
        }

        string zipB64 = System.Convert.ToBase64String(mdapiZip);
        var handler = new MockHttpMessageHandler((_, callIndex, _) =>
        {
            string xml = callIndex == 1
                ? """<retrieveResponse xmlns="http://soap.sforce.com/2006/04/metadata"><result><done>false</done><id>09S001</id><state>Queued</state></result></retrieveResponse>"""
                : $"""
                   <checkRetrieveStatusResponse xmlns="http://soap.sforce.com/2006/04/metadata">
                     <result>
                       <done>true</done>
                       <id>09S001</id>
                       <status>Succeeded</status>
                       <success>true</success>
                       <zipFile>{zipB64}</zipFile>
                     </result>
                   </checkRetrieveStatusResponse>
                   """;
            return Task.FromResult(SoapResponse(xml));
        });

        string tmpOut = Path.Combine(Path.GetTempPath(), $"force-sdr-retrieve-{Guid.NewGuid():N}");
        try
        {
            var registry = new RegistryAccess();
            var requested = new ComponentSet([new MetadataMember("Hello", "ApexClass")], registry) { ApiVersion = "68.0" };
            using var http = new HttpClient(handler);
            using var client = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "TOKEN"), http, registry);

            RetrieveOperationResult result = await client.RetrieveToDirectoryAsync(
                requested,
                tmpOut,
                MetadataFormat.Source,
                polling: new PollingOptions { PollInterval = TimeSpan.FromMilliseconds(1) });

            Assert.True(result.Status.Success);
            Assert.True(File.Exists(Path.Combine(tmpOut, "main", "default", "classes", "Hello.cls")));
            Assert.True(File.Exists(Path.Combine(tmpOut, "main", "default", "classes", "Hello.cls-meta.xml")));
            Assert.Contains("<name>ApexClass</name>", handler.Requests[0].Body, StringComparison.Ordinal);

            // Verify WSDL sequence order inside <request>
            XDocument reqDoc = XDocument.Parse(handler.Requests[0].Body);
            XElement reqEl = reqDoc.Descendants().First(e => e.Name.LocalName == "request");
            Assert.Equal(["apiVersion", "singlePackage", "unpackaged"], reqEl.Elements().Select(e => e.Name.LocalName).ToArray());
        }
        finally
        {
            if (Directory.Exists(tmpOut))
            {
                Directory.Delete(tmpOut, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("../../evil.txt")]
    [InlineData("nested/../../evil.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("C:/absolute.txt")]
    [InlineData(@"..\outside.txt")]
    [InlineData("classes/bad\0.cls")]
    public async Task RetrieveToDirectoryAsync_RejectsZipSlipInMetadataFormatExtraction(string entryPath)
    {
        byte[] maliciousZip;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteZipText(zip, entryPath, "pwned");
            }

            maliciousZip = ms.ToArray();
        }

        string zipB64 = System.Convert.ToBase64String(maliciousZip);
        var handler = new MockHttpMessageHandler((_, callIndex, _) =>
        {
            string xml = callIndex == 1
                ? """<retrieveResponse xmlns="http://soap.sforce.com/2006/04/metadata"><result><done>false</done><id>09S002</id><state>Queued</state></result></retrieveResponse>"""
                : $"""<checkRetrieveStatusResponse xmlns="http://soap.sforce.com/2006/04/metadata"><result><done>true</done><id>09S002</id><status>Succeeded</status><success>true</success><zipFile>{zipB64}</zipFile></result></checkRetrieveStatusResponse>""";
            return Task.FromResult(SoapResponse(xml));
        });

        string tmpOut = Path.Combine(Path.GetTempPath(), $"force-sdr-slip-{Guid.NewGuid():N}", "nested");
        try
        {
            var requested = new ComponentSet([new MetadataMember("Hello", "ApexClass")]) { ApiVersion = "68.0" };
            using var http = new HttpClient(handler);
            using var client = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "TOKEN"), http);

            await Assert.ThrowsAsync<ConversionException>(() =>
                client.RetrieveToDirectoryAsync(
                    requested,
                    tmpOut,
                    MetadataFormat.Metadata,
                    polling: new PollingOptions { PollInterval = TimeSpan.FromMilliseconds(1) }));
        }
        finally
        {
            string parent = Path.GetDirectoryName(tmpOut)!;
            if (Directory.Exists(parent))
            {
                Directory.Delete(parent, recursive: true);
            }
        }
    }

    [Fact]
    public async Task VersionGuards_EnforceRunRelevantTests66AndJwt68()
    {
        var handler = new MockHttpMessageHandler((_, _, _) =>
            Task.FromResult(SoapResponse("""<deployResponse xmlns="http://soap.sforce.com/2006/04/metadata"><result><done>false</done><id>0AfOK</id><state>Queued</state></result></deployResponse>""")));
        using var http = new HttpClient(handler);

        // RunRelevantTests blocked on 65.0
        using (var c65 = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "OPAQUE", "65.0"), http))
        {
            MetadataApiException ex = await Assert.ThrowsAsync<MetadataApiException>(() =>
                c65.StartDeployAsync([0x50, 0x4b, 0x05, 0x06], new DeployOptions { TestLevel = TestLevel.RunRelevantTests }));
            Assert.Contains("66.0", ex.Message, StringComparison.Ordinal);
            Assert.Empty(handler.Requests);
        }

        // RunRelevantTests allowed on 66.0
        using (var c66 = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "OPAQUE", "66.0"), http))
        {
            AsyncResult res = await c66.StartDeployAsync([0x50, 0x4b, 0x05, 0x06], new DeployOptions { TestLevel = TestLevel.RunRelevantTests });
            Assert.Equal("0AfOK", res.Id);
            Assert.Single(handler.Requests);
        }

        // JWT blocked on 67.0 before sending HTTP request
        string jwt = MakeJwtToken();
        Assert.True(JwtTokenHelper.IsJwtAccessToken(jwt));
        Assert.False(JwtTokenHelper.IsJwtAccessToken("00D_OPAQUE"));
        using (var cJwt67 = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), jwt, "67.0"), http))
        {
            MetadataApiException ex = await Assert.ThrowsAsync<MetadataApiException>(() =>
                cJwt67.ListMetadataAsync([new ListMetadataQuery("ApexClass")]));
            Assert.Contains("68.0", ex.Message, StringComparison.Ordinal);
            Assert.Single(handler.Requests); // No extra request sent
        }

        // JWT allowed on 68.0
        var jwtHandler = new MockHttpMessageHandler((_, _, _) =>
            Task.FromResult(SoapResponse("""<listMetadataResponse xmlns="http://soap.sforce.com/2006/04/metadata"/>""")));
        using var jwtHttp = new HttpClient(jwtHandler);
        using (var cJwt68 = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), jwt, "68.0"), jwtHttp))
        {
            IReadOnlyList<FileProperties> items = await cJwt68.ListMetadataAsync([new ListMetadataQuery("ApexClass")]);
            Assert.Empty(items);
            Assert.Single(jwtHandler.Requests);
        }
    }

    [Fact]
    public async Task SoapTransport_HandlesFaultsRedactsTokenRejectsDtdAndRetries503()
    {
        const string secretToken = "SUPER_SECRET_SESSION_999";

        // 1. SOAP fault with echoed token -> redacted in MetadataApiException
        var faultHandler = new MockHttpMessageHandler((_, _, _) =>
            Task.FromResult(SoapResponse(
                $"<soapenv:Fault><faultcode>sf:INVALID_SESSION_ID</faultcode><faultstring>Bad session {secretToken}</faultstring></soapenv:Fault>",
                HttpStatusCode.InternalServerError)));
        using (var http = new HttpClient(faultHandler))
        using (var client = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), secretToken), http))
        {
            MetadataApiException ex = await Assert.ThrowsAsync<MetadataApiException>(() =>
                client.ListMetadataAsync([new ListMetadataQuery("ApexClass")]));
            Assert.Equal("sf:INVALID_SESSION_ID", ex.FaultCode);
            Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
            Assert.DoesNotContain(secretToken, ex.Message, StringComparison.Ordinal);
            Assert.Contains("[REDACTED]", ex.Message, StringComparison.Ordinal);
        }

        // 2. DTD/XXE response rejected
        var dtdHandler = new MockHttpMessageHandler((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e \"boom\">]><soapenv:Envelope xmlns:soapenv=\"http://schemas.xmlsoap.org/soap/envelope/\"><soapenv:Body><listMetadataResponse/></soapenv:Body></soapenv:Envelope>",
                    Encoding.UTF8,
                    "text/xml")
            }));
        using (var http = new HttpClient(dtdHandler))
        using (var client = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), secretToken), http))
        {
            MetadataApiException ex = await Assert.ThrowsAsync<MetadataApiException>(() =>
                client.ListMetadataAsync([new ListMetadataQuery("ApexClass")]));
            Assert.Contains("invalid XML", ex.Message, StringComparison.Ordinal);
        }

        // 3. Transient 503 retries and succeeds
        var retryHandler = new MockHttpMessageHandler((_, callIndex, _) =>
            callIndex == 1
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("unavailable") })
                : Task.FromResult(SoapResponse("""<listMetadataResponse xmlns="http://soap.sforce.com/2006/04/metadata"/>""")));
        using (var http = new HttpClient(retryHandler))
        using (var client = new MetadataApiClient(
            new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), secretToken),
            http,
            defaultPollingOptions: new PollingOptions { MaxRetryableErrors = 2 }))
        {
            IReadOnlyList<FileProperties> items = await client.ListMetadataAsync([new ListMetadataQuery("ApexClass")]);
            Assert.Empty(items);
            Assert.Equal(2, retryHandler.Requests.Count);
        }

        // 4. CancellationToken aborts polling
        var cts = new CancellationTokenSource();
        var cancelHandler = new MockHttpMessageHandler((_, callIndex, _) =>
        {
            if (callIndex >= 2)
            {
                cts.Cancel();
            }

            string xml = callIndex == 1
                ? """<deployResponse xmlns="http://soap.sforce.com/2006/04/metadata"><result><done>false</done><id>0AfPOLL</id><state>Queued</state></result></deployResponse>"""
                : """<checkDeployStatusResponse xmlns="http://soap.sforce.com/2006/04/metadata"><result><done>false</done><id>0AfPOLL</id><status>InProgress</status><success>false</success></result></checkDeployStatusResponse>""";
            return Task.FromResult(SoapResponse(xml));
        });
        using (var http = new HttpClient(cancelHandler))
        using (var client = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), secretToken), http))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                client.DeployAsync(
                    [0x50, 0x4b, 0x05, 0x06],
                    polling: new PollingOptions { PollInterval = TimeSpan.FromSeconds(5) },
                    cancellationToken: cts.Token));
        }
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    [Fact]
    public void DeployFileResponses_SanitizesTypesHandlesUiBundleDestructiveWarningsAndDeduplicates()
    {
        var registry = new RegistryAccess();
        VirtualTreeContainer tree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/proj/lwc/myCard/myCard.js"] = "export default class MyCard {}",
            ["/proj/lwc/myCard/myCard.js-meta.xml"] = "<LightningComponentBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion></LightningComponentBundle>",
            ["/proj/settings/Account.settings-meta.xml"] = "<AccountSettings xmlns=\"http://soap.sforce.com/2006/04/metadata\"/>",
            ["/proj/globalValueSets/Tier.globalValueSet-meta.xml"] = "<GlobalValueSet xmlns=\"http://soap.sforce.com/2006/04/metadata\"/>",
            ["/proj/email/Sales.emailFolder-meta.xml"] = "<EmailFolder xmlns=\"http://soap.sforce.com/2006/04/metadata\"/>",
            ["/proj/classes/Gone.cls"] = "public class Gone {}",
            ["/proj/classes/Gone.cls-meta.xml"] = "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>",
            ["/proj/uiBundles/app/app.uibundle-meta.xml"] = "<UIBundle xmlns=\"http://soap.sforce.com/2006/04/metadata\"><masterLabel>App</masterLabel></UIBundle>",
            ["/proj/uiBundles/app/dist/index.html"] = "<html></html>"
        });

        ComponentSet set = ComponentSet.FromSource(new FromSourceOptions
        {
            FsPaths = ["/proj"],
            Tree = tree,
            Registry = registry,
            UseFsForceIgnore = false
        });

        var details = new DeployDetails(
            ComponentFailures:
            [
                new DeployMessage(false, null, "LightningComponentBundle", false, "", false,
                    "lwc/myCard/myCard.js", "markup://c:myCard", null, null,
                    "[Line: 3, Col: 5] Bad syntax", "Error", false)
            ],
            ComponentSuccesses:
            [
                // Duplicate success for failing LWC must be suppressed
                new DeployMessage(true, null, "LightningComponentBundle", false, "", false,
                    "lwc/myCard/myCard.js", "markup://c:myCard", null, null, null, null, true),
                new DeployMessage(false, null, "AccountSettings", true, "", false,
                    "settings/Account.settings", "Account", null, null, null, null, true),
                new DeployMessage(true, null, "GlobalValueSet", false, "", false,
                    "globalValueSets/Tier.globalValueSet", "Tier__gvs", null, null, null, null, true),
                new DeployMessage(false, null, "EmailTemplateFolder", true, "", false,
                    "email/Sales-meta.xml", "Sales", null, null, null, null, true),
                new DeployMessage(true, null, "UIBundle", false, "", false,
                    "uiBundles/app/app.uibundle-meta.xml", "app", null, null, null, null, true),
                new DeployMessage(false, null, "UIBundleResource", true, "", false,
                    "uiBundles/app/dist/index.html", "app/dist/index.html", null, null, null, null, true),
                // Internal UIBundle file must be filtered out
                new DeployMessage(false, null, "UIBundleResource", true, "", false,
                    "uiBundles/app/webapplicationcontentindex.json", "app/webapplicationcontentindex.json", null, null, null, null, true),
                // Real Salesforce checkDeployStatus responses include package.xml with null componentType
                new DeployMessage(false, null, null, false, "", false,
                    "package.xml", "package.xml", null, null, null, null, true),
                // Destructive warning "No ApexClass named: Gone found" -> Deleted
                new DeployMessage(false, null, "ApexClass", false, "", false,
                    "destructiveChangesPost.xml", "destructiveChangesPost.xml", null, null,
                    "No ApexClass named: Gone found", "Warning", true)
            ],
            RunTestResult: null);

        var status = new DeployStatus(
            "0Af1", RequestStatus.Failed, false, true, false, "", "", "", null, null, null, null,
            null, null, null, null, false, true, false, 1, 5, 6, 0, 0, 0, details, [], []);

        var result = new DeployOperationResult(status, set, 100, 10);
        IReadOnlyList<FileResponse> responses = result.GetFileResponses();

        Assert.Contains(responses, r => r.Type == "LightningComponentBundle" && r.FullName == "myCard" && r.State == ComponentStatus.Failed && r.LineNumber == 3 && r.ColumnNumber == 5);
        Assert.DoesNotContain(responses, r => r.Type == "LightningComponentBundle" && r.State != ComponentStatus.Failed);
        Assert.Contains(responses, r => r.Type == "Settings" && r.FullName == "Account" && r.State == ComponentStatus.Created);
        Assert.Contains(responses, r => r.Type == "GlobalValueSet" && r.FullName == "Tier" && r.State == ComponentStatus.Changed);
        Assert.Contains(responses, r => r.Type == "EmailFolder" && r.FullName == "Sales" && r.State == ComponentStatus.Created);
        Assert.Contains(responses, r => r.Type == "UIBundle" && r.FilePath?.Replace('\\', '/') == "/proj/uiBundles/app/dist/index.html" && r.State == ComponentStatus.Created);
        Assert.DoesNotContain(responses, r => r.FilePath?.Contains("webapplicationcontentindex.json", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(responses, r => string.Equals(r.FullName, "package.xml", StringComparison.Ordinal));
        Assert.Contains(responses, r => r.Type == "ApexClass" && r.FullName == "Gone" && r.State == ComponentStatus.Deleted);

        // SanitizeDeployMessage strips document extension preserving folder path
        DeployMessage docMsg = FileResponseBuilder.SanitizeDeployMessage(new DeployMessage(
            false, null, "Document", true, "", false, "documents/MyFolder/Logo.png", "MyFolder/Logo.png", null, null, null, null, true));
        Assert.Equal("MyFolder/Logo", docMsg.FullName);

        // Componentless fallback strips leading zip/ and excludes package.xml
        DeployOperationResult noSet = new(
            status with
            {
                Details = new DeployDetails(
                    [],
                    [
                        new DeployMessage(false, null, "ApexClass", true, "", false, "zip/classes/Foo.cls", "Foo", null, null, null, null, true),
                        new DeployMessage(false, null, "Package", false, "", false, "zip/package.xml", "package.xml", null, null, null, null, true)
                    ],
                    null)
            },
            Components: null,
            10,
            1);
        FileResponse single = Assert.Single(noSet.GetFileResponses());
        Assert.Equal("classes/Foo.cls", single.FilePath);
    }

    [Fact]
    public void RetrieveFileResponses_MarksLocalComponentsChangedNewCreatedAndMessagesFailed()
    {
        var registry = new RegistryAccess();
        VirtualTreeContainer localTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/local/classes/Existing.cls"] = "public class Existing {}",
            ["/local/classes/Existing.cls-meta.xml"] = "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>"
        });
        VirtualTreeContainer retrievedTree = VirtualTreeContainer.FromTextFiles(new Dictionary<string, string>
        {
            ["/ret/classes/Existing.cls"] = "public class Existing { /* v2 */ }",
            ["/ret/classes/Existing.cls-meta.xml"] = "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>",
            ["/ret/classes/BrandNew.cls"] = "public class BrandNew {}",
            ["/ret/classes/BrandNew.cls-meta.xml"] = "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>"
        });

        var localSet = ComponentSet.FromSource(new FromSourceOptions { FsPaths = ["/local"], Tree = localTree, Registry = registry, UseFsForceIgnore = false });
        // Manifest-only member (no local file on disk) must still report Created, not Changed
        localSet.Add(new MetadataMember("BrandNew", "ApexClass"));
        var retrievedSet = ComponentSet.FromSource(new FromSourceOptions { FsPaths = ["/ret"], Tree = retrievedTree, Registry = registry, UseFsForceIgnore = false });

        var status = new RetrieveStatus(
            "09S1", RequestStatus.Succeeded, true, true, null, null, [],
            [
                new RetrieveMessage("package.xml", "Entity of type 'ApexClass' named 'MissingCls' cannot be found"),
                new RetrieveMessage("package.xml", "Generic warning without quotes")
            ],
            ZipBase64: null);

        var op = new RetrieveOperationResult(status, null, RetrievedComponents: retrievedSet, LocalComponents: localSet);
        IReadOnlyList<FileResponse> responses = op.GetFileResponses();

        Assert.Contains(responses, r => r.Type == "ApexClass" && r.FullName == "MissingCls" && r.State == ComponentStatus.Failed);
        Assert.Contains(responses, r => r.Type == "" && r.State == ComponentStatus.Failed && r.Error == "Generic warning without quotes");
        Assert.Contains(responses, r => r.Type == "ApexClass" && r.FullName == "Existing" && r.State == ComponentStatus.Changed && r.FilePath?.Replace('\\', '/') == "/ret/classes/Existing.cls");
        Assert.Contains(responses, r => r.Type == "ApexClass" && r.FullName == "BrandNew" && r.State == ComponentStatus.Created && r.FilePath?.Replace('\\', '/') == "/ret/classes/BrandNew.cls");
    }

    [Fact]
    public async Task DeployRest_SendsMultipartFormDataPollsRestStatusAndSupportsQuickDeploy()
    {
        var requests = new List<(Uri Uri, HttpMethod Method, string? Auth, string Body, string? ContentType)>();
        var handler = new RawHttpMessageHandler(async (req, callIndex, ct) =>
        {
            string body = req.Content is null ? string.Empty : await req.Content.ReadAsStringAsync(ct);
            requests.Add((req.RequestUri!, req.Method, req.Headers.Authorization?.ToString(), body, req.Content?.Headers.ContentType?.ToString()));

            string json = callIndex switch
            {
                1 => """{"id":"0AfREST1","done":false,"state":"Queued"}""",
                2 => """
                     {
                       "id": "0AfREST1",
                       "deployResult": {
                         "id": "0AfREST1",
                         "status": "Succeeded",
                         "success": true,
                         "done": true,
                         "checkOnly": true,
                         "createdBy": "005A",
                         "createdByName": "Admin",
                         "createdDate": "2026-01-01T00:00:00.000Z",
                         "ignoreWarnings": false,
                         "rollbackOnError": true,
                         "runTestsEnabled": true,
                         "numberComponentErrors": 0,
                         "numberComponentsDeployed": 1,
                         "numberComponentsTotal": 1,
                         "numberTestErrors": 0,
                         "numberTestsCompleted": 1,
                         "numberTestsTotal": 1,
                         "details": {
                           "componentSuccesses": {
                             "changed": true,
                             "componentType": "ApexClass",
                             "created": false,
                             "createdDate": "2026-01-01T00:00:01.000Z",
                             "deleted": false,
                             "fileName": "classes/Demo.cls",
                             "fullName": "Demo",
                             "success": true
                           },
                           "runTestResult": {
                             "numFailures": 0,
                             "numTestsRun": 1,
                             "totalTime": 12.5,
                             "successes": {
                               "id": "01p1",
                               "methodName": "testOk",
                               "name": "DemoTest",
                               "time": 12.5
                             }
                           }
                         }
                       }
                     }
                     """,
                _ => """{"id":"0AfQUICK"}"""
            };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });

        // REST allows JWT tokens even on API < 68.0
        string jwt = MakeJwtToken();
        using var http = new HttpClient(handler);
        using var client = new MetadataApiClient(
            new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), jwt, "66.0"),
            http);

        DeployOperationResult result = await client.DeployAsync(
            [0x50, 0x4b, 0x05, 0x06],
            new DeployOptions { UseRest = true, CheckOnly = true, TestLevel = TestLevel.RunRelevantTests, RollbackOnError = true },
            polling: new PollingOptions { PollInterval = TimeSpan.FromMilliseconds(1) });

        string quickId = await client.DeployRecentValidationAsync("0AfREST1", useRest: true);

        Assert.True(result.Status.Success);
        Assert.Equal("0AfQUICK", quickId);
        Assert.Single(result.Status.Details!.ComponentSuccesses);
        Assert.Single(result.Status.Details.RunTestResult!.Successes);
        Assert.Equal($"Bearer {jwt}", requests[0].Auth);
        Assert.StartsWith("multipart/form-data", requests[0].ContentType, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("entity_content", requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("deployOptions", requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("RunRelevantTests", requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("includeDetails=true", requests[1].Uri.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpMethod.Get, requests[1].Method);
        Assert.Contains("validatedDeployRequestId", requests[2].Body, StringComparison.Ordinal);

        // RunRelevantTests < 66.0 is still blocked for REST too
        using var c65 = new MetadataApiClient(
            new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), jwt, "65.0"),
            http);
        await Assert.ThrowsAsync<MetadataApiException>(() =>
            c65.StartDeployAsync([0x50, 0x4b, 0x05, 0x06], new DeployOptions { UseRest = true, TestLevel = TestLevel.RunRelevantTests }));
    }

    [Fact]
    public async Task RetrieveToDirectoryAsync_WithMergeTrue_UpdatesExistingFilesInPlaceAndReportsChangedAndCreated()
    {
        byte[] mdapiZip;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteZipText(zip, "unpackaged/classes/Existing.cls", "public class Existing { Integer v = 2; }");
                WriteZipText(zip, "unpackaged/classes/Existing.cls-meta.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?><ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>");
                WriteZipText(zip, "unpackaged/classes/NewOne.cls", "public class NewOne {}");
                WriteZipText(zip, "unpackaged/classes/NewOne.cls-meta.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?><ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>");
                WriteZipText(zip, "unpackaged/package.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Package xmlns=\"http://soap.sforce.com/2006/04/metadata\"><types><members>Existing</members><members>NewOne</members><name>ApexClass</name></types><version>68.0</version></Package>");
            }

            mdapiZip = ms.ToArray();
        }

        string zipB64 = System.Convert.ToBase64String(mdapiZip);
        var handler = new MockHttpMessageHandler((_, callIndex, _) =>
        {
            string xml = callIndex == 1
                ? """<retrieveResponse xmlns="http://soap.sforce.com/2006/04/metadata"><result><done>false</done><id>09SMRG</id><state>Queued</state></result></retrieveResponse>"""
                : $"""<checkRetrieveStatusResponse xmlns="http://soap.sforce.com/2006/04/metadata"><result><done>true</done><id>09SMRG</id><status>Succeeded</status><success>true</success><zipFile>{zipB64}</zipFile></result></checkRetrieveStatusResponse>""";
            return Task.FromResult(SoapResponse(xml));
        });

        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-ret-merge-{Guid.NewGuid():N}");
        try
        {
            string pkgA = Path.Combine(tmp, "pkg-a", "classes");
            string defaultOut = Path.Combine(tmp, "pkg-default");
            Directory.CreateDirectory(pkgA);
            Directory.CreateDirectory(defaultOut);
            string existingCls = Path.Combine(pkgA, "Existing.cls");
            File.WriteAllText(existingCls, "public class Existing { Integer v = 1; }");
            File.WriteAllText(Path.Combine(pkgA, "Existing.cls-meta.xml"),
                "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>");

            var registry = new RegistryAccess();
            ComponentSet localSet = ComponentSet.FromSource(new FromSourceOptions
            {
                FsPaths = [Path.Combine(tmp, "pkg-a")],
                Registry = registry,
                UseFsForceIgnore = false
            });
            localSet.ApiVersion = "68.0";

            using var http = new HttpClient(handler);
            using var client = new MetadataApiClient(new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "TOKEN"), http, registry);

            RetrieveOperationResult res = await client.RetrieveToDirectoryAsync(
                localSet,
                defaultOut,
                MetadataFormat.Source,
                polling: new PollingOptions { PollInterval = TimeSpan.FromMilliseconds(1) },
                merge: true);

            Assert.Contains("Integer v = 2;", File.ReadAllText(existingCls), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(defaultOut, "main", "default", "classes", "NewOne.cls")));
            IReadOnlyList<FileResponse> fileResponses = res.GetFileResponses();
            Assert.Contains(fileResponses, r => r.FullName == "Existing" && r.State == ComponentStatus.Changed);
            Assert.Contains(fileResponses, r => r.FullName == "NewOne" && r.State == ComponentStatus.Created);
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DefaultHttpClient_NegotiatesGzipAndDecompressesSoapResponse()
    {
        string? observedAcceptEncoding = null;
        string soapXml =
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
              <soapenv:Body>
                <listMetadataResponse>
                  <result>
                    <createdById>005A</createdById>
                    <createdByName>Alice</createdByName>
                    <createdDate>2026-01-01T00:00:00.000Z</createdDate>
                    <fileName>classes/Compressed.cls</fileName>
                    <fullName>Compressed</fullName>
                    <id>01pC</id>
                    <lastModifiedById>005B</lastModifiedById>
                    <lastModifiedByName>Bob</lastModifiedByName>
                    <lastModifiedDate>2026-02-01T00:00:00.000Z</lastModifiedDate>
                    <type>ApexClass</type>
                  </result>
                </listMetadataResponse>
              </soapenv:Body>
            </soapenv:Envelope>
            """;

        byte[] gzipBytes;
        using (var compressed = new MemoryStream())
        {
            using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(Encoding.UTF8.GetBytes(soapXml));
            }

            gzipBytes = compressed.ToArray();
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task serverTask = Task.Run(async () =>
        {
            using TcpClient tcp = await listener.AcceptTcpClientAsync();
            await using NetworkStream stream = tcp.GetStream();
            var buf = new byte[8192];
            using var ms = new MemoryStream();
            int headerEnd = -1;
            int contentLength = 0;

            while (headerEnd < 0)
            {
                int read = await stream.ReadAsync(buf);
                if (read == 0)
                {
                    return;
                }

                ms.Write(buf, 0, read);
                byte[] soFar = ms.ToArray();
                string text = Encoding.ASCII.GetString(soFar);
                headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (headerEnd >= 0)
                {
                    foreach (string line in text[..headerEnd].Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("Accept-Encoding:", StringComparison.OrdinalIgnoreCase))
                        {
                            observedAcceptEncoding = line["Accept-Encoding:".Length..].Trim();
                        }
                        else if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            _ = int.TryParse(line["Content-Length:".Length..].Trim(), out contentLength);
                        }
                    }
                }
            }

            int bodyStart = headerEnd + 4;
            while ((int)ms.Length - bodyStart < contentLength)
            {
                int read = await stream.ReadAsync(buf);
                if (read == 0)
                {
                    break;
                }

                ms.Write(buf, 0, read);
            }

            string responseHeader =
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/xml; charset=utf-8\r\n" +
                "Content-Encoding: gzip\r\n" +
                $"Content-Length: {gzipBytes.Length}\r\n" +
                "Connection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(responseHeader));
            await stream.WriteAsync(gzipBytes);
            await stream.FlushAsync();
        });

        using var client = new MetadataApiClient(
            new StaticMetadataConnection(new Uri($"http://127.0.0.1:{port}"), "TOKEN"));
        IReadOnlyList<FileProperties> items = await client.ListMetadataAsync([new ListMetadataQuery("ApexClass")]);
        await serverTask;

        Assert.NotNull(observedAcceptEncoding);
        Assert.Contains("gzip", observedAcceptEncoding, StringComparison.OrdinalIgnoreCase);
        FileProperties item = Assert.Single(items);
        Assert.Equal("Compressed", item.FullName);
        Assert.Equal("Bob", item.LastModifiedByName);
    }

    [Fact]
    public async Task ListMetadataAsync_RunsMultiBatchQueriesConcurrentlyAndPreservesBatchOrder()
    {
        int active = 0;
        var sawConcurrency = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new RawHttpMessageHandler(async (req, _, ct) =>
        {
            string body = await req.Content!.ReadAsStringAsync(ct);
            int current = Interlocked.Increment(ref active);
            if (current >= 2)
            {
                sawConcurrency.TrySetResult(true);
            }
            else
            {
                await Task.WhenAny(sawConcurrency.Task, Task.Delay(TimeSpan.FromSeconds(5), ct));
            }

            XDocument doc = XDocument.Parse(body);
            string[] types = doc.Descendants()
                .Where(e => e.Name.LocalName == "type")
                .Select(e => e.Value)
                .ToArray();

            var sb = new StringBuilder();
            sb.Append("""<listMetadataResponse xmlns="http://soap.sforce.com/2006/04/metadata">""");
            foreach (string t in types)
            {
                sb.Append($"""<result><fullName>{t}_Item</fullName><type>{t}</type><fileName>{t}.file</fileName><id>id_{t}</id></result>""");
            }

            sb.Append("</listMetadataResponse>");
            return SoapResponse(sb.ToString());
        });

        using var http = new HttpClient(handler);
        using var client = new MetadataApiClient(
            new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "TOKEN"),
            http);

        ListMetadataQuery[] queries = Enumerable.Range(0, 9)
            .Select(i => new ListMetadataQuery($"Type{i}"))
            .ToArray();

        IReadOnlyList<FileProperties> items = await client.ListMetadataAsync(queries);

        Assert.True(sawConcurrency.Task.IsCompletedSuccessfully, "Expected >= 2 listMetadata batches to execute concurrently.");
        Assert.Equal(
            Enumerable.Range(0, 9).Select(i => $"Type{i}_Item"),
            items.Select(i => i.FullName));
    }

    [Fact]
    public async Task ListMetadataAsync_And_Retrieve_StreamingParser_HandlesNilEmptyAndLargePayloads()
    {
        var largeZipPayload = new string('A', 200_000);
        int call = 0;
        var handler = new RawHttpMessageHandler((_, _, _) =>
        {
            call++;
            if (call == 1)
            {
                return Task.FromResult(SoapResponse("""<listMetadataResponse xmlns="http://soap.sforce.com/2006/04/metadata"/>"""));
            }

            if (call == 2)
            {
                var sb = new StringBuilder();
                sb.Append("""<listMetadataResponse xmlns="http://soap.sforce.com/2006/04/metadata" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">""");
                sb.Append("""<result xsi:nil="true"/>""");
                for (int i = 0; i < 600; i++)
                {
                    sb.Append($"""<result><fullName>Cls_{i}</fullName><type>ApexClass</type><fileName>classes/Cls_{i}.cls</fileName><id>01p{i:D5}</id><namespacePrefix xsi:nil="true"/><manageableState>unmanaged</manageableState><lastModifiedByName>User{i}</lastModifiedByName></result>""");
                }

                sb.Append("</listMetadataResponse>");
                return Task.FromResult(SoapResponse(sb.ToString()));
            }

            return Task.FromResult(SoapResponse(
                $"""
                <checkRetrieveStatusResponse xmlns="http://soap.sforce.com/2006/04/metadata" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                  <result>
                    <id>09S_BIG</id>
                    <status>Succeeded</status>
                    <success>true</success>
                    <done>true</done>
                    <errorMessage xsi:nil="true"/>
                    <messages><fileName>package.xml</fileName><problem>Notice</problem></messages>
                    <fileProperties><fullName>Cls_0</fullName><type>ApexClass</type><fileName>classes/Cls_0.cls</fileName><id>01p0</id><lastModifiedByName>Bob</lastModifiedByName></fileProperties>
                    <zipFile>{largeZipPayload}</zipFile>
                  </result>
                </checkRetrieveStatusResponse>
                """));
        });

        using var http = new HttpClient(handler);
        using var client = new MetadataApiClient(
            new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "TOKEN"),
            http);

        IReadOnlyList<FileProperties> empty = await client.ListMetadataAsync([new ListMetadataQuery("ApexClass")]);
        Assert.Empty(empty);

        IReadOnlyList<FileProperties> many = await client.ListMetadataAsync([new ListMetadataQuery("ApexClass")]);
        Assert.Equal(600, many.Count);
        Assert.Null(many[0].NamespacePrefix);
        Assert.Equal("Cls_599", many[599].FullName);
        Assert.Equal("User599", many[599].LastModifiedByName);

        RetrieveStatus status = await client.CheckRetrieveStatusAsync("09S_BIG", includeZip: true);
        Assert.True(status.Done);
        Assert.True(status.Success);
        Assert.Null(status.ErrorMessage);
        Assert.Single(status.Messages);
        Assert.Single(status.FileProperties);
        Assert.Equal(largeZipPayload.Length, status.ZipBase64!.Length);
    }

    [Fact]
    public async Task SoapTransport_StreamingResponse_ObservesCancellationDuringBodyRead()
    {
        var secondReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] prefix = Encoding.UTF8.GetBytes(
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/">
              <soapenv:Body>
                <listMetadataResponse xmlns="http://soap.sforce.com/2006/04/metadata">
                  <result><fullName>Partial</fullName>
            """);

        var handler = new RawHttpMessageHandler((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new PrefixThenStallStream(prefix, secondReadStarted))
            }));

        using var http = new HttpClient(handler);
        using var client = new MetadataApiClient(
            new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "TOKEN"),
            http);

        using var cts = new CancellationTokenSource();
        Task<IReadOnlyList<FileProperties>> call = client.ListMetadataAsync(
            [new ListMetadataQuery("ApexClass")],
            cancellationToken: cts.Token);

        await secondReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => call.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ListMetadataAsync_CancelsSiblingBatchesAndRethrowsOriginalFailurePromptly()
    {
        var siblingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var siblingCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFault = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new RawHttpMessageHandler(async (request, _, ct) =>
        {
            string body = await request.Content!.ReadAsStringAsync(ct);
            if (body.Contains("Type0", StringComparison.Ordinal))
            {
                await releaseFault.Task.WaitAsync(ct);
                return SoapResponse(
                    """<soapenv:Fault><faultcode>sf:INVALID_TYPE</faultcode><faultstring>Unknown metadata type</faultstring></soapenv:Fault>""",
                    HttpStatusCode.InternalServerError);
            }

            siblingStarted.TrySetResult();
            using CancellationTokenRegistration reg = ct.Register(() => siblingCanceled.TrySetResult());
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("Unreachable");
        });

        using var http = new HttpClient(handler);
        using var client = new MetadataApiClient(
            new StaticMetadataConnection(new Uri("https://example.my.salesforce.com"), "TOKEN"),
            http);

        ListMetadataQuery[] queries = Enumerable.Range(0, 6)
            .Select(i => new ListMetadataQuery($"Type{i}"))
            .ToArray();

        Task<IReadOnlyList<FileProperties>> call = client.ListMetadataAsync(queries);
        await siblingStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseFault.TrySetResult();

        MetadataApiException ex = await Assert.ThrowsAsync<MetadataApiException>(
            () => call.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal("sf:INVALID_TYPE", ex.FaultCode);
        await siblingCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class PrefixThenStallStream(byte[] prefix, TaskCompletionSource secondReadStarted) : Stream
    {
        private bool _sentPrefix;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sentPrefix)
            {
                _sentPrefix = true;
                int len = Math.Min(prefix.Length, buffer.Length);
                prefix.AsMemory(0, len).CopyTo(buffer);
                return len;
            }

            secondReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class RawHttpMessageHandler(Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        private int _calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int idx = Interlocked.Increment(ref _calls);
            return responder(request, idx, cancellationToken);
        }
    }

    private static void WriteZipText(ZipArchive zip, string entryName, string content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName);
        using Stream stream = entry.Open();
        stream.Write(Encoding.UTF8.GetBytes(content));
    }
}
