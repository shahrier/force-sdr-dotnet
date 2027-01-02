using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace ForceSdr.Tests;

public sealed class CliUnitTests
{
    private const string SecretToken = "00DTEST_SUPER_SECRET_TOKEN_XYZ";

    [Fact]
    public async Task Stdio_Resolve_IncludesDirectoryNameOnParentsAndChildren()
    {
        string fixtureDir = Path.Combine(GetRepoRoot(), "parity", "fixtures", "resolve-basic", "force-app");
        using var proc = StartCli("stdio");

        JsonDocument doc = await SendRpcAsync(proc, "1", "resolve", new { path = fixtureDir });
        await SendRpcAsync(proc, "2", "shutdown", new { });
        await proc.WaitForExitAsync();

        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        JsonElement components = doc.RootElement.GetProperty("result").GetProperty("components");
        JsonElement invoiceObj = components.EnumerateArray()
            .First(c => c.GetProperty("typeName").GetString() == "CustomObject"
                        && c.GetProperty("fullName").GetString() == "Invoice__c");

        Assert.Equal("objects", invoiceObj.GetProperty("directoryName").GetString());

        JsonElement children = invoiceObj.GetProperty("children");
        Assert.Contains(children.EnumerateArray(), c =>
            c.GetProperty("typeName").GetString() == "CustomField"
            && c.GetProperty("directoryName").GetString() == "fields");
        Assert.Contains(children.EnumerateArray(), c =>
            c.GetProperty("typeName").GetString() == "ValidationRule"
            && c.GetProperty("directoryName").GetString() == "validationRules");
    }

    [Fact]
    public async Task Stdio_ClientList_IncludesAttributionFields()
    {
        using var server = new LoopbackHttpServer((method, path, body) =>
        {
            Assert.Equal("POST", method);
            Assert.StartsWith("/services/Soap/m/", path, StringComparison.Ordinal);
            return (200, "text/xml; charset=utf-8",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                  <soapenv:Body>
                    <listMetadataResponse>
                      <result>
                        <createdById>005000000000001AAA</createdById>
                        <createdByName>Alice Admin</createdByName>
                        <createdDate>2026-01-01T00:00:00.000Z</createdDate>
                        <fileName>classes/Demo.cls</fileName>
                        <fullName>Demo</fullName>
                        <id>01p000000000001AAA</id>
                        <lastModifiedById>005000000000002AAA</lastModifiedById>
                        <lastModifiedByName>Bob Builder</lastModifiedByName>
                        <lastModifiedDate>2026-02-02T12:34:56.000Z</lastModifiedDate>
                        <manageableState>unmanaged</manageableState>
                        <type>ApexClass</type>
                      </result>
                    </listMetadataResponse>
                  </soapenv:Body>
                </soapenv:Envelope>
                """);
        });

        using var proc = StartCli("stdio");
        JsonDocument doc = await SendRpcAsync(proc, "list-1", "client.list", new
        {
            instanceUrl = server.BaseUrl,
            accessToken = SecretToken,
            queries = new[] { new { type = "ApexClass" } }
        });
        // Send a second request in the same stdio session to confirm shared HttpClient reuse.
        JsonDocument doc2 = await SendRpcAsync(proc, "list-2", "client.list", new
        {
            instanceUrl = server.BaseUrl,
            accessToken = SecretToken,
            queries = new[] { new { type = "ApexClass" } }
        });
        await SendRpcAsync(proc, "bye", "shutdown", new { });
        await proc.WaitForExitAsync();

        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.True(doc2.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("Demo", doc2.RootElement.GetProperty("result").GetProperty("items")[0].GetProperty("fullName").GetString());
        JsonElement item = doc.RootElement.GetProperty("result").GetProperty("items")[0];
        Assert.Equal("Demo", item.GetProperty("fullName").GetString());
        Assert.Equal("005000000000001AAA", item.GetProperty("createdById").GetString());
        Assert.Equal("Alice Admin", item.GetProperty("createdByName").GetString());
        Assert.Equal("005000000000002AAA", item.GetProperty("lastModifiedById").GetString());
        Assert.Equal("Bob Builder", item.GetProperty("lastModifiedByName").GetString());
    }

    [Fact]
    public async Task Stdio_MultiplexesConcurrentRequestsByIdWithoutInterleaving()
    {
        int active = 0;
        var sawConcurrency = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var server = new LoopbackHttpServer((_, _, body) =>
        {
            int current = Interlocked.Increment(ref active);
            if (current >= 2)
            {
                sawConcurrency.TrySetResult(true);
            }
            else
            {
                // Hold the first request until at least one concurrent request enters the handler.
                sawConcurrency.Task.Wait(TimeSpan.FromSeconds(5));
            }

            string name = body.Contains("<type>ApexTrigger</type>", StringComparison.Ordinal) ? "Trig"
                : body.Contains("<type>Flow</type>", StringComparison.Ordinal) ? "MyFlow"
                : body.Contains("<type>CustomLabel</type>", StringComparison.Ordinal) ? "MyLabel"
                : "Demo";

            return (200, "text/xml; charset=utf-8",
                $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                  <soapenv:Body>
                    <listMetadataResponse>
                      <result>
                        <createdById>005A</createdById>
                        <createdByName>Alice</createdByName>
                        <createdDate>2026-01-01T00:00:00.000Z</createdDate>
                        <fileName>{name}</fileName>
                        <fullName>{name}</fullName>
                        <id>01p1</id>
                        <lastModifiedById>005B</lastModifiedById>
                        <lastModifiedByName>Bob</lastModifiedByName>
                        <lastModifiedDate>2026-02-02T00:00:00.000Z</lastModifiedDate>
                        <type>ApexClass</type>
                      </result>
                    </listMetadataResponse>
                  </soapenv:Body>
                </soapenv:Envelope>
                """);
        });

        using var proc = StartCli("stdio");
        (string Id, string Type, string ExpectedName)[] requests =
        [
            ("req-1", "ApexClass", "Demo"),
            ("req-2", "ApexTrigger", "Trig"),
            ("req-3", "Flow", "MyFlow"),
            ("req-4", "CustomLabel", "MyLabel")
        ];

        // Write all 4 requests + shutdown back-to-back before reading any response line.
        foreach ((string id, string type, _) in requests)
        {
            string payload = JsonSerializer.Serialize(new
            {
                id,
                method = "client.list",
                @params = new
                {
                    instanceUrl = server.BaseUrl,
                    accessToken = SecretToken,
                    queries = new[] { new { type } }
                }
            });
            await proc.StandardInput.WriteLineAsync(payload);
        }

        await proc.StandardInput.WriteLineAsync("""{"id":"bye","method":"shutdown","params":{}}""");
        await proc.StandardInput.FlushAsync();

        var lines = new List<string>();
        string? line;
        while ((line = await proc.StandardOutput.ReadLineAsync()) is not null)
        {
            lines.Add(line);
        }

        await proc.WaitForExitAsync();

        Assert.Equal(0, proc.ExitCode);
        Assert.True(sawConcurrency.Task.IsCompletedSuccessfully, "Expected at least 2 concurrent in-flight requests.");
        Assert.Equal(5, lines.Count);

        var responsesById = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        string? lastId = null;
        foreach (string raw in lines)
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement.Clone();
            Assert.True(root.GetProperty("ok").GetBoolean(), raw);
            string id = root.GetProperty("id").GetString()!;
            responsesById[id] = root;
            lastId = id;
        }

        Assert.Equal("bye", lastId);
        Assert.True(responsesById["bye"].GetProperty("result").GetProperty("bye").GetBoolean());
        foreach ((string id, _, string expectedName) in requests)
        {
            Assert.Equal(expectedName, responsesById[id].GetProperty("result").GetProperty("items")[0].GetProperty("fullName").GetString());
        }
    }

    [Fact]
    public async Task Stdio_ClientRetrieve_ReturnsErrorFieldsMessagesFilePropertiesAndHonorsPolling()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-cli-ret-{Guid.NewGuid():N}");
        try
        {
            int pollCount = 0;
            string zipBase64 = BuildSampleMdapiZip();
            using var server = new LoopbackHttpServer((_, _, body) =>
            {
                if (body.Contains("<retrieve", StringComparison.Ordinal))
                {
                    return (200, "text/xml; charset=utf-8",
                        """
                        <?xml version="1.0" encoding="UTF-8"?>
                        <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                          <soapenv:Body>
                            <retrieveResponse>
                              <result><id>09S001</id><done>false</done><state>Queued</state></result>
                            </retrieveResponse>
                          </soapenv:Body>
                        </soapenv:Envelope>
                        """);
                }

                pollCount++;
                if (pollCount == 1)
                {
                    return (200, "text/xml; charset=utf-8",
                        """
                        <?xml version="1.0" encoding="UTF-8"?>
                        <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                          <soapenv:Body>
                            <checkRetrieveStatusResponse>
                              <result><id>09S001</id><done>false</done><status>InProgress</status><success>false</success></result>
                            </checkRetrieveStatusResponse>
                          </soapenv:Body>
                        </soapenv:Envelope>
                        """);
                }

                return (200, "text/xml; charset=utf-8",
                    $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                      <soapenv:Body>
                        <checkRetrieveStatusResponse>
                          <result>
                            <id>09S001</id>
                            <done>true</done>
                            <status>Succeeded</status>
                            <success>true</success>
                            <errorMessage>Partial warning</errorMessage>
                            <errorStatusCode>UNKNOWN_EXCEPTION</errorStatusCode>
                            <fileProperties>
                              <createdById>005A</createdById>
                              <createdByName>Alice</createdByName>
                              <createdDate>2026-01-01T00:00:00.000Z</createdDate>
                              <fileName>classes/Hello.cls</fileName>
                              <fullName>Hello</fullName>
                              <id>01pA</id>
                              <lastModifiedById>005B</lastModifiedById>
                              <lastModifiedByName>Bob</lastModifiedByName>
                              <lastModifiedDate>2026-03-01T00:00:00.000Z</lastModifiedDate>
                              <type>ApexClass</type>
                            </fileProperties>
                            <messages>
                              <fileName>package.xml</fileName>
                              <problem>Entity of type 'StandardValueSet' named 'CaseStatus' cannot be found</problem>
                            </messages>
                            <zipFile>{zipBase64}</zipFile>
                          </result>
                        </checkRetrieveStatusResponse>
                      </soapenv:Body>
                    </soapenv:Envelope>
                    """);
            });

            using var proc = StartCli("stdio");
            JsonDocument doc = await SendRpcAsync(proc, "ret-1", "client.retrieve", new
            {
                instanceUrl = server.BaseUrl,
                accessToken = SecretToken,
                outputDir = tmp,
                include = new[] { new { type = "ApexClass", fullName = "Hello" } },
                pollIntervalMs = 10,
                timeoutSeconds = 5
            });
            await SendRpcAsync(proc, "bye", "shutdown", new { });
            await proc.WaitForExitAsync();

            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(2, pollCount);
            JsonElement res = doc.RootElement.GetProperty("result");
            Assert.Equal("Partial warning", res.GetProperty("errorMessage").GetString());
            Assert.Equal("UNKNOWN_EXCEPTION", res.GetProperty("errorStatusCode").GetString());

            JsonElement msg = res.GetProperty("messages")[0];
            Assert.Equal("package.xml", msg.GetProperty("fileName").GetString());
            Assert.Contains("StandardValueSet", msg.GetProperty("problem").GetString(), StringComparison.Ordinal);

            JsonElement fp = res.GetProperty("fileProperties")[0];
            Assert.Equal("005A", fp.GetProperty("createdById").GetString());
            Assert.Equal("Alice", fp.GetProperty("createdByName").GetString());
            Assert.Equal("005B", fp.GetProperty("lastModifiedById").GetString());
            Assert.Equal("Bob", fp.GetProperty("lastModifiedByName").GetString());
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
    public async Task Stdio_ClientDeploy_ReturnsComponentFailuresAndTestFailures()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"force-sdr-cli-dep-{Guid.NewGuid():N}");
        try
        {
            string classesDir = Path.Combine(tmp, "classes");
            Directory.CreateDirectory(classesDir);
            File.WriteAllText(Path.Combine(classesDir, "Broken.cls"), "public class Broken {}");
            File.WriteAllText(
                Path.Combine(classesDir, "Broken.cls-meta.xml"),
                "<ApexClass xmlns=\"http://soap.sforce.com/2006/04/metadata\"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>");

            using var server = new LoopbackHttpServer((_, _, body) =>
            {
                if (body.Contains("<deploy", StringComparison.Ordinal) && !body.Contains("checkDeployStatus", StringComparison.Ordinal))
                {
                    return (200, "text/xml; charset=utf-8",
                        """
                        <?xml version="1.0" encoding="UTF-8"?>
                        <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                          <soapenv:Body>
                            <deployResponse>
                              <result><id>0AfDEP1</id><done>false</done><state>Queued</state></result>
                            </deployResponse>
                          </soapenv:Body>
                        </soapenv:Envelope>
                        """);
                }

                return (200, "text/xml; charset=utf-8", BuildFailedDeployStatusSoap("0AfDEP1"));
            });

            using var proc = StartCli("stdio");
            JsonDocument doc = await SendRpcAsync(proc, "dep-1", "client.deploy", new
            {
                instanceUrl = server.BaseUrl,
                accessToken = SecretToken,
                path = tmp,
                checkOnly = true,
                pollIntervalMs = 10,
                timeoutSeconds = 5
            });
            await SendRpcAsync(proc, "bye", "shutdown", new { });
            await proc.WaitForExitAsync();

            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            JsonElement res = doc.RootElement.GetProperty("result");
            Assert.False(res.GetProperty("success").GetBoolean());

            JsonElement compFailure = res.GetProperty("componentFailures")[0];
            Assert.Equal("ApexClass", compFailure.GetProperty("componentType").GetString());
            Assert.Equal("Broken", compFailure.GetProperty("fullName").GetString());
            Assert.Equal("classes/Broken.cls", compFailure.GetProperty("fileName").GetString());
            Assert.Equal("Unexpected token", compFailure.GetProperty("problem").GetString());
            Assert.Equal("Error", compFailure.GetProperty("problemType").GetString());
            Assert.Equal(4, compFailure.GetProperty("lineNumber").GetInt32());
            Assert.Equal(12, compFailure.GetProperty("columnNumber").GetInt32());

            JsonElement testFailure = res.GetProperty("testFailures")[0];
            Assert.Equal("BrokenTest", testFailure.GetProperty("name").GetString());
            Assert.Equal("failsAssertion", testFailure.GetProperty("methodName").GetString());
            Assert.Equal("Assertion Failed", testFailure.GetProperty("message").GetString());
            Assert.Equal("Class.BrokenTest.failsAssertion: line 10", testFailure.GetProperty("stackTrace").GetString());
            Assert.Equal("Class", testFailure.GetProperty("type").GetString());
            Assert.Equal(42.5, testFailure.GetProperty("time").GetDouble());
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
    public async Task Stdio_ClientQuickDeploy_SoapAndRestPollToCompletion()
    {
        int soapPolls = 0;
        int restPolls = 0;
        using var server = new LoopbackHttpServer((method, path, body) =>
        {
            if (path.Contains("/services/data/", StringComparison.Ordinal))
            {
                if (method == "POST")
                {
                    Assert.Contains("0AfVAL_REST", body, StringComparison.Ordinal);
                    return (200, "application/json", """{"id":"0AfQD_REST","done":false,"state":"Queued"}""");
                }

                restPolls++;
                return (200, "application/json", restPolls == 1
                    ? """{"id":"0AfQD_REST","deployResult":{"id":"0AfQD_REST","done":false,"status":"InProgress","success":false}}"""
                    : """
                      {
                        "id": "0AfQD_REST",
                        "deployResult": {
                          "id": "0AfQD_REST",
                          "done": true,
                          "status": "Failed",
                          "success": false,
                          "checkOnly": false,
                          "numberComponentsDeployed": 0,
                          "numberComponentsTotal": 1,
                          "numberComponentErrors": 1,
                          "numberTestsCompleted": 1,
                          "numberTestsTotal": 1,
                          "numberTestErrors": 1,
                          "details": {
                            "componentFailures": [
                              {
                                "componentType": "ApexClass",
                                "fullName": "Broken",
                                "fileName": "classes/Broken.cls",
                                "problem": "Unexpected token",
                                "problemType": "Error",
                                "lineNumber": 4,
                                "columnNumber": 12,
                                "success": false,
                                "created": false,
                                "changed": false,
                                "deleted": false
                              }
                            ],
                            "runTestResult": {
                              "numFailures": 1,
                              "numTestsRun": 1,
                              "totalTime": 12.5,
                              "failures": [
                                {
                                  "id": "01pT1",
                                  "name": "BrokenTest",
                                  "methodName": "failsAssertion",
                                  "message": "Assertion Failed",
                                  "stackTrace": "Class.BrokenTest.failsAssertion: line 10",
                                  "type": "Class",
                                  "time": 12.5,
                                  "packageName": "BrokenTest"
                                }
                              ]
                            }
                          }
                        }
                      }
                      """);
            }

            if (body.Contains("deployRecentValidation", StringComparison.Ordinal))
            {
                Assert.Contains("0AfVAL_SOAP", body, StringComparison.Ordinal);
                return (200, "text/xml; charset=utf-8",
                    """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                      <soapenv:Body>
                        <deployRecentValidationResponse><result>0AfQD_SOAP</result></deployRecentValidationResponse>
                      </soapenv:Body>
                    </soapenv:Envelope>
                    """);
            }

            soapPolls++;
            return (200, "text/xml; charset=utf-8", soapPolls == 1
                ? """
                  <?xml version="1.0" encoding="UTF-8"?>
                  <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                    <soapenv:Body>
                      <checkDeployStatusResponse>
                        <result><id>0AfQD_SOAP</id><done>false</done><status>InProgress</status><success>false</success></result>
                      </checkDeployStatusResponse>
                    </soapenv:Body>
                  </soapenv:Envelope>
                  """
                : BuildFailedDeployStatusSoap("0AfQD_SOAP"));
        });

        using var proc = StartCli("stdio");
        JsonDocument soapDoc = await SendRpcAsync(proc, "qd-soap", "client.quickDeploy", new
        {
            instanceUrl = server.BaseUrl,
            accessToken = SecretToken,
            validationId = "0AfVAL_SOAP",
            useRest = false,
            pollIntervalMs = 10,
            timeoutSeconds = 5
        });
        JsonDocument restDoc = await SendRpcAsync(proc, "qd-rest", "client.quickDeploy", new
        {
            instanceUrl = server.BaseUrl,
            accessToken = SecretToken,
            validationId = "0AfVAL_REST",
            useRest = true,
            pollIntervalMs = 10,
            timeoutSeconds = 5
        });
        await SendRpcAsync(proc, "bye", "shutdown", new { });
        await proc.WaitForExitAsync();

        Assert.True(soapDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(2, soapPolls);
        JsonElement soapRes = soapDoc.RootElement.GetProperty("result");
        Assert.Equal("0AfQD_SOAP", soapRes.GetProperty("id").GetString());
        Assert.False(soapRes.GetProperty("usedRest").GetBoolean());
        Assert.Single(soapRes.GetProperty("componentFailures").EnumerateArray());
        Assert.Single(soapRes.GetProperty("testFailures").EnumerateArray());

        Assert.True(restDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(2, restPolls);
        JsonElement restRes = restDoc.RootElement.GetProperty("result");
        Assert.Equal("0AfQD_REST", restRes.GetProperty("id").GetString());
        Assert.True(restRes.GetProperty("usedRest").GetBoolean());
        Assert.Single(restRes.GetProperty("componentFailures").EnumerateArray());
        Assert.Single(restRes.GetProperty("testFailures").EnumerateArray());
    }

    [Fact]
    public async Task Stdio_ClientQuickDeploy_PreservesFaultCodeAndRedactsToken()
    {
        using var server = new LoopbackHttpServer((_, path, body) =>
        {
            if (path.Contains("/services/data/", StringComparison.Ordinal))
            {
                return (400, "application/json",
                    $$"""[{"errorCode":"INVALID_OPERATION","message":"Cannot quick deploy with {{SecretToken}}"}]""");
            }

            string faultCode = body.Contains("<validationId>soapenv</validationId>", StringComparison.Ordinal)
                ? "soapenv:Client"
                : "sf:INVALID_ID_FIELD";

            return (500, "text/xml; charset=utf-8",
                $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/">
                  <soapenv:Body>
                    <soapenv:Fault>
                      <faultcode>{faultCode}</faultcode>
                      <faultstring>Bad id for session {SecretToken}</faultstring>
                    </soapenv:Fault>
                  </soapenv:Body>
                </soapenv:Envelope>
                """);
        });

        using var proc = StartCli("stdio");
        JsonDocument soapErr = await SendRpcAsync(proc, "err-soap", "client.quickDeploy", new
        {
            instanceUrl = server.BaseUrl,
            accessToken = SecretToken,
            validationId = "bad"
        });
        JsonDocument soapEnvErr = await SendRpcAsync(proc, "err-soapenv", "client.quickDeploy", new
        {
            instanceUrl = server.BaseUrl,
            accessToken = SecretToken,
            validationId = "soapenv"
        });
        JsonDocument restErr = await SendRpcAsync(proc, "err-rest", "client.quickDeploy", new
        {
            instanceUrl = server.BaseUrl,
            accessToken = SecretToken,
            validationId = "bad",
            useRest = true
        });
        await SendRpcAsync(proc, "bye", "shutdown", new { });
        await proc.WaitForExitAsync();

        Assert.False(soapErr.RootElement.GetProperty("ok").GetBoolean());
        JsonElement soapError = soapErr.RootElement.GetProperty("error");
        Assert.Equal("INVALID_ID_FIELD", soapError.GetProperty("errorCode").GetString());
        Assert.DoesNotContain(SecretToken, soapError.GetProperty("error").GetString(), StringComparison.Ordinal);

        Assert.False(soapEnvErr.RootElement.GetProperty("ok").GetBoolean());
        JsonElement soapEnvError = soapEnvErr.RootElement.GetProperty("error");
        Assert.Equal("soapenv:Client", soapEnvError.GetProperty("errorCode").GetString());
        Assert.DoesNotContain(SecretToken, soapEnvError.GetProperty("error").GetString(), StringComparison.Ordinal);

        Assert.False(restErr.RootElement.GetProperty("ok").GetBoolean());
        JsonElement restError = restErr.RootElement.GetProperty("error");
        Assert.Equal("INVALID_OPERATION", restError.GetProperty("errorCode").GetString());
        Assert.DoesNotContain(SecretToken, restError.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cli_ClientQuickDeploy_OneShotCommandSucceeds()
    {
        using var server = new LoopbackHttpServer((_, _, body) =>
        {
            if (body.Contains("deployRecentValidation", StringComparison.Ordinal))
            {
                return (200, "text/xml; charset=utf-8",
                    """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                      <soapenv:Body>
                        <deployRecentValidationResponse><result>0AfONE</result></deployRecentValidationResponse>
                      </soapenv:Body>
                    </soapenv:Envelope>
                    """);
            }

            return (200, "text/xml; charset=utf-8",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                  <soapenv:Body>
                    <checkDeployStatusResponse>
                      <result>
                        <id>0AfONE</id>
                        <done>true</done>
                        <status>Succeeded</status>
                        <success>true</success>
                        <checkOnly>false</checkOnly>
                        <numberComponentsDeployed>1</numberComponentsDeployed>
                        <numberComponentsTotal>1</numberComponentsTotal>
                        <numberComponentErrors>0</numberComponentErrors>
                        <numberTestsCompleted>0</numberTestsCompleted>
                        <numberTestsTotal>0</numberTestsTotal>
                        <numberTestErrors>0</numberTestErrors>
                      </result>
                    </checkDeployStatusResponse>
                  </soapenv:Body>
                </soapenv:Envelope>
                """);
        });

        using var proc = StartCli(
            [
                "client", "quick-deploy",
                "--validation-id", "0AfVAL1",
                "--poll-interval-ms", "10",
                "--timeout-seconds", "5",
                "--instance-url", server.BaseUrl,
                "--access-token-env", "TEST_FORCE_SDR_TOKEN"
            ],
            new Dictionary<string, string> { ["TEST_FORCE_SDR_TOKEN"] = SecretToken });

        string stdout = await proc.StandardOutput.ReadToEndAsync();
        string stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        Assert.Equal(0, proc.ExitCode);
        Assert.True(string.IsNullOrEmpty(stderr), stderr);

        using JsonDocument doc = JsonDocument.Parse(stdout);
        Assert.Equal("0AfONE", doc.RootElement.GetProperty("id").GetString());
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Empty(doc.RootElement.GetProperty("componentFailures").EnumerateArray());
        Assert.Empty(doc.RootElement.GetProperty("testFailures").EnumerateArray());
    }

    [Fact]
    public async Task Stdio_And_Cli_ClientCancelDeploy_Succeeds()
    {
        using var server = new LoopbackHttpServer((_, _, body) =>
        {
            Assert.Contains("cancelDeploy", body, StringComparison.Ordinal);
            Assert.Contains("0AfCANCEL1", body, StringComparison.Ordinal);
            return (200, "text/xml; charset=utf-8",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
                  <soapenv:Body>
                    <cancelDeployResponse>
                      <result><id>0AfCANCEL1</id><done>true</done></result>
                    </cancelDeployResponse>
                  </soapenv:Body>
                </soapenv:Envelope>
                """);
        });

        using var stdio = StartCli("stdio");
        JsonDocument rpcDoc = await SendRpcAsync(stdio, "cancel-1", "client.cancelDeploy", new
        {
            instanceUrl = server.BaseUrl,
            accessToken = SecretToken,
            deployId = "0AfCANCEL1"
        });
        await SendRpcAsync(stdio, "bye", "shutdown", new { });
        await stdio.WaitForExitAsync();

        Assert.True(rpcDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("0AfCANCEL1", rpcDoc.RootElement.GetProperty("result").GetProperty("id").GetString());
        Assert.True(rpcDoc.RootElement.GetProperty("result").GetProperty("done").GetBoolean());

        using var cli = StartCli(
            [
                "client", "cancel-deploy",
                "--deploy-id", "0AfCANCEL1",
                "--instance-url", server.BaseUrl,
                "--access-token-env", "TEST_FORCE_SDR_TOKEN"
            ],
            new Dictionary<string, string> { ["TEST_FORCE_SDR_TOKEN"] = SecretToken });

        string stdout = await cli.StandardOutput.ReadToEndAsync();
        string stderr = await cli.StandardError.ReadToEndAsync();
        await cli.WaitForExitAsync();

        Assert.Equal(0, cli.ExitCode);
        Assert.True(string.IsNullOrEmpty(stderr), stderr);

        using JsonDocument cliDoc = JsonDocument.Parse(stdout);
        Assert.Equal("0AfCANCEL1", cliDoc.RootElement.GetProperty("id").GetString());
        Assert.True(cliDoc.RootElement.GetProperty("done").GetBoolean());
    }

    [Fact]
    public async Task Cli_ClientCancelDeploy_NormalizesSfFaultCode()
    {
        using var server = new LoopbackHttpServer((_, _, _) =>
            (500, "text/xml; charset=utf-8",
                $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/">
                  <soapenv:Body>
                    <soapenv:Fault>
                      <faultcode>sf:UNKNOWN_EXCEPTION</faultcode>
                      <faultstring>Invalid parameter value for {SecretToken}</faultstring>
                    </soapenv:Fault>
                  </soapenv:Body>
                </soapenv:Envelope>
                """));

        using var cli = StartCli(
            [
                "client", "cancel-deploy",
                "--deploy-id", "bogus",
                "--instance-url", server.BaseUrl,
                "--access-token-env", "TEST_FORCE_SDR_TOKEN"
            ],
            new Dictionary<string, string> { ["TEST_FORCE_SDR_TOKEN"] = SecretToken });

        string stdout = await cli.StandardOutput.ReadToEndAsync();
        string stderr = await cli.StandardError.ReadToEndAsync();
        await cli.WaitForExitAsync();

        Assert.NotEqual(0, cli.ExitCode);
        Assert.True(string.IsNullOrEmpty(stdout), stdout);

        using JsonDocument errDoc = JsonDocument.Parse(stderr);
        Assert.Equal("UNKNOWN_EXCEPTION", errDoc.RootElement.GetProperty("errorCode").GetString());
        Assert.DoesNotContain(SecretToken, errDoc.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    private static string BuildFailedDeployStatusSoap(string deployId) =>
        $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns="http://soap.sforce.com/2006/04/metadata">
          <soapenv:Body>
            <checkDeployStatusResponse>
              <result>
                <id>{deployId}</id>
                <done>true</done>
                <status>Failed</status>
                <success>false</success>
                <checkOnly>false</checkOnly>
                <numberComponentsDeployed>0</numberComponentsDeployed>
                <numberComponentsTotal>1</numberComponentsTotal>
                <numberComponentErrors>1</numberComponentErrors>
                <numberTestsCompleted>1</numberTestsCompleted>
                <numberTestsTotal>1</numberTestsTotal>
                <numberTestErrors>1</numberTestErrors>
                <details>
                  <componentFailures>
                    <changed>false</changed>
                    <columnNumber>12</columnNumber>
                    <componentType>ApexClass</componentType>
                    <created>false</created>
                    <deleted>false</deleted>
                    <fileName>classes/Broken.cls</fileName>
                    <fullName>Broken</fullName>
                    <lineNumber>4</lineNumber>
                    <problem>Unexpected token</problem>
                    <problemType>Error</problemType>
                    <success>false</success>
                  </componentFailures>
                  <runTestResult>
                    <numFailures>1</numFailures>
                    <numTestsRun>1</numTestsRun>
                    <totalTime>42.5</totalTime>
                    <failures>
                      <id>01pT1</id>
                      <message>Assertion Failed</message>
                      <methodName>failsAssertion</methodName>
                      <name>BrokenTest</name>
                      <packageName>BrokenTest</packageName>
                      <stackTrace>Class.BrokenTest.failsAssertion: line 10</stackTrace>
                      <time>42.5</time>
                      <type>Class</type>
                    </failures>
                  </runTestResult>
                </details>
              </result>
            </checkDeployStatusResponse>
          </soapenv:Body>
        </soapenv:Envelope>
        """;

    private static string BuildSampleMdapiZip()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(archive, "unpackaged/package.xml",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Package xmlns="http://soap.sforce.com/2006/04/metadata">
                  <types><members>Hello</members><name>ApexClass</name></types>
                  <version>68.0</version>
                </Package>
                """);
            WriteZipEntry(archive, "unpackaged/classes/Hello.cls", "public class Hello {}");
            WriteZipEntry(archive, "unpackaged/classes/Hello.cls-meta.xml",
                """<ApexClass xmlns="http://soap.sforce.com/2006/04/metadata"><apiVersion>68.0</apiVersion><status>Active</status></ApexClass>""");
        }

        return System.Convert.ToBase64String(ms.ToArray());
    }

    private static void WriteZipEntry(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }

    private static async Task<JsonDocument> SendRpcAsync(Process proc, string id, string method, object parameters)
    {
        string payload = JsonSerializer.Serialize(new { id, method, @params = parameters });
        await proc.StandardInput.WriteLineAsync(payload);
        await proc.StandardInput.FlushAsync();
        string? line = await proc.StandardOutput.ReadLineAsync();
        Assert.False(string.IsNullOrEmpty(line), $"No response line received for RPC '{method}'.");
        return JsonDocument.Parse(line);
    }

    private static Process StartCli(string singleArg) => StartCli([singleArg]);

    private static Process StartCli(IEnumerable<string> cliArgs, IDictionary<string, string>? env = null)
    {
        string dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var psi = new ProcessStartInfo(dotnetHost)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(GetCliDllPath());
        foreach (string arg in cliArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        if (env is not null)
        {
            foreach ((string key, string value) in env)
            {
                psi.Environment[key] = value;
            }
        }

        return Process.Start(psi) ?? throw new InvalidOperationException("Failed to start force-sdr CLI process.");
    }

    private static string GetCliDllPath()
    {
        string repoRoot = GetRepoRoot();
        string config = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? "Release"
            : "Debug";
        string primary = Path.Combine(repoRoot, "src", "ForceSdr.Cli", "bin", config, "net10.0", "force-sdr.dll");
        if (File.Exists(primary))
        {
            return primary;
        }

        string fallbackConfig = config == "Release" ? "Debug" : "Release";
        string fallback = Path.Combine(repoRoot, "src", "ForceSdr.Cli", "bin", fallbackConfig, "net10.0", "force-sdr.dll");
        if (File.Exists(fallback))
        {
            return fallback;
        }

        throw new FileNotFoundException($"Could not locate force-sdr.dll at '{primary}' or '{fallback}'.");
    }

    private static string GetRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ForceSdr.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate ForceSdr.sln.");
    }

    private sealed class LoopbackHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<string, string, string, (int StatusCode, string ContentType, string Body)> _handler;
        private readonly Task _loop;
        private readonly ConcurrentBag<Task> _clients = [];

        public LoopbackHttpServer(Func<string, string, string, (int StatusCode, string ContentType, string Body)> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}";
            _loop = Task.Run(AcceptLoopAsync);
        }

        public string BaseUrl { get; }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }

                _clients.Add(Task.Run(() => HandleClientAsync(client)));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            await using (NetworkStream stream = client.GetStream())
            {
                var buffer = new byte[8192];
                using var ms = new MemoryStream();
                int headerEnd = -1;
                int contentLength = 0;

                while (headerEnd < 0)
                {
                    int read = await stream.ReadAsync(buffer, _cts.Token);
                    if (read == 0)
                    {
                        return;
                    }

                    ms.Write(buffer, 0, read);
                    byte[] soFar = ms.ToArray();
                    headerEnd = FindHeaderEnd(soFar);
                    if (headerEnd >= 0)
                    {
                        string headersText = Encoding.ASCII.GetString(soFar, 0, headerEnd);
                        foreach (string line in headersText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            {
                                _ = int.TryParse(line["Content-Length:".Length..].Trim(), out contentLength);
                            }
                        }
                    }
                }

                int bodyStart = headerEnd + 4;
                while ((int)ms.Length - bodyStart < contentLength)
                {
                    int read = await stream.ReadAsync(buffer, _cts.Token);
                    if (read == 0)
                    {
                        break;
                    }

                    ms.Write(buffer, 0, read);
                }

                byte[] full = ms.ToArray();
                string headerBlock = Encoding.ASCII.GetString(full, 0, headerEnd);
                string requestLine = headerBlock.Split("\r\n", 2)[0];
                string[] parts = requestLine.Split(' ');
                string method = parts.Length > 0 ? parts[0] : "GET";
                string path = parts.Length > 1 ? parts[1] : "/";
                string body = contentLength > 0
                    ? Encoding.UTF8.GetString(full, bodyStart, Math.Min(contentLength, full.Length - bodyStart))
                    : string.Empty;

                (int statusCode, string contentType, string responseBody) = _handler(method, path, body);
                byte[] respBytes = Encoding.UTF8.GetBytes(responseBody);
                string reason = statusCode switch
                {
                    200 => "OK",
                    400 => "Bad Request",
                    500 => "Internal Server Error",
                    _ => "Error"
                };
                string responseHeader =
                    $"HTTP/1.1 {statusCode} {reason}\r\n" +
                    $"Content-Type: {contentType}\r\n" +
                    $"Content-Length: {respBytes.Length}\r\n" +
                    "Connection: close\r\n\r\n";
                byte[] headerBytes = Encoding.ASCII.GetBytes(responseHeader);
                await stream.WriteAsync(headerBytes, _cts.Token);
                await stream.WriteAsync(respBytes, _cts.Token);
                await stream.FlushAsync(_cts.Token);
            }
        }

        private static int FindHeaderEnd(byte[] data)
        {
            for (int i = 0; i <= data.Length - 4; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                {
                    return i;
                }
            }

            return -1;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try
            {
                _loop.Wait(TimeSpan.FromSeconds(1));
                Task.WaitAll(_clients.ToArray(), TimeSpan.FromSeconds(1));
            }
            catch
            {
                // Ignore shutdown exceptions.
            }

            _cts.Dispose();
        }
    }
}
