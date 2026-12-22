using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Services.EventMediator.Events;
using FWO.Test.Mocks;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Components.Forms;
using NSubstitute;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    public class FileUploadServiceTest
    {
        private static readonly string kAllowedFileFormats = ".png,.csv";
        private static readonly string kLogoText = "logo-bytes";
        private static readonly List<string> kValidImportCsvLines =
        [
            "App-Server-Name,External-App-ID,App-Server-Typ,App-IP-Address-Range",
            "Server1,App1,TypeA,not-an-ip",
            "Server2,App2,MissingType,10.0.0.2/32",
            "broken|line"
        ];
        private static readonly string kValidImportCsv = string.Join(Environment.NewLine, kValidImportCsvLines);
        private static readonly List<string> kLabelledImportCsvLines =
        [
            "App-Server-Name;External-App-ID;App-Server-Typ;App-IP-Address-Range;label:Stage;Remark",
            "Server2;App2;MissingType;10.0.0.2/32;Prod;x"
        ];
        private static readonly string kLabelledImportCsv = string.Join(Environment.NewLine, kLabelledImportCsvLines);

        [Test]
        public async Task ReadFileToBytes_WithSupportedFile_PublishesSuccessAndAllowsLogoImport()
        {
            RecordingEventMediator mediator = new();
            using TestMiddlewareClient middlewareClient = new();
            FileUploadService service = CreateService(mediator, middlewareClient);
            ReadOnlyMemory<byte> logoBytes = GetLogoBytes();
            InputFileChangeEventArgs args = CreateInputFileChangeEventArgs("logo.png", "image/png", logoBytes, logoBytes.Length);

            FileUploadEventArgs result = await service.ReadFileToBytes(args);
            FileUploadEventArgs logoResult = service.ImportCustomLogo();

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True);
                Assert.That(logoResult.Success, Is.True);
                Assert.That(logoResult.Data, Is.EqualTo(Convert.ToBase64String(logoBytes.ToArray())));
                Assert.That(mediator.PublishedEvents, Has.Count.EqualTo(2));
                Assert.That(mediator.PublishedEvents[0].Name, Is.EqualTo(nameof(FileUploadService.ReadFileToBytes)));
                Assert.That(mediator.PublishedEvents[1].Name, Is.EqualTo(nameof(FileUploadService.ImportCustomLogo)));
            });
        }

        [Test]
        public async Task ReadFileToBytes_RejectsUnsupportedExtension()
        {
            RecordingEventMediator mediator = new();
            using TestMiddlewareClient middlewareClient = new();
            FileUploadService service = CreateService(mediator, middlewareClient);
            ReadOnlyMemory<byte> logoBytes = GetLogoBytes();
            InputFileChangeEventArgs args = CreateInputFileChangeEventArgs("logo.txt", "text/plain", logoBytes, logoBytes.Length);

            FileUploadEventArgs result = await service.ReadFileToBytes(args);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error!.Message, Is.EqualTo("E5430"));
                Assert.That(mediator.PublishedEvents, Has.Count.EqualTo(1));
                Assert.That(mediator.PublishedEvents[0].Name, Is.EqualTo(nameof(FileUploadService.ReadFileToBytes)));
            });
        }

        [Test]
        public async Task ReadFileToBytes_RejectsOversizedFile()
        {
            RecordingEventMediator mediator = new();
            using TestMiddlewareClient middlewareClient = new();
            FileUploadService service = CreateService(mediator, middlewareClient);
            ReadOnlyMemory<byte> logoBytes = GetLogoBytes();
            InputFileChangeEventArgs args = CreateInputFileChangeEventArgs("logo.png", "image/png", logoBytes, GlobalConst.MaxUploadFileSize + 1);

            FileUploadEventArgs result = await service.ReadFileToBytes(args);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error!.Message, Is.EqualTo("E5431"));
                Assert.That(mediator.PublishedEvents, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task ImportAppServersFromCsv_PublishesErrorsForMalformedAndInvalidRows()
        {
            RecordingEventMediator mediator = new();
            using TestMiddlewareClient middlewareClient = new();
            FileUploadService service = CreateService(mediator, middlewareClient);
            await service.ReadFileToBytes(CreateInputFileChangeEventArgs("apps.csv", "text/csv", Encoding.UTF8.GetBytes(kValidImportCsv), kValidImportCsv.Length));

            await service.ImportAppServersFromCSV("apps.csv");

            AppServerImportEvent importEvent = (AppServerImportEvent)mediator.PublishedEvents.Last(eventItem => eventItem.Name == nameof(FileUploadService.ImportAppServersFromCSV)).Event;
            AppServerImportEventArgs eventArgs = importEvent.EventArgs ?? throw new AssertionException("Missing app server import event args.");

            Assert.Multiple(() =>
            {
                Assert.That(mediator.PublishedEvents.Any(eventItem => eventItem.Name == nameof(FileUploadService.ImportAppServersFromCSV)), Is.True);
                Assert.That(eventArgs.Success, Is.False);
                Assert.That(eventArgs.Errors, Has.Count.EqualTo(3));
                Assert.That(eventArgs.Appserver, Is.Empty);
                Assert.That(eventArgs.Errors.Any(error => error.Message == "E5422"), Is.True);
                Assert.That(eventArgs.Errors.Any(error => error.Message == "E5423"), Is.True);
                Assert.That(eventArgs.Errors.Any(error => error.Message?.Contains("owner_appservertype_notfound") == true), Is.True);
            });
        }

        [Test]
        public async Task ImportAppServersFromCsv_AcceptsLabelColumnsAndWarnsAboutUnknownColumns()
        {
            RecordingEventMediator mediator = new();
            using TestMiddlewareClient middlewareClient = new();
            FileUploadService service = CreateService(mediator, middlewareClient);
            await service.ReadFileToBytes(CreateInputFileChangeEventArgs("apps.csv", "text/csv", Encoding.UTF8.GetBytes(kLabelledImportCsv), kLabelledImportCsv.Length));

            await service.ImportAppServersFromCSV("apps.csv");

            AppServerImportEvent importEvent = (AppServerImportEvent)mediator.PublishedEvents.Last(eventItem => eventItem.Name == nameof(FileUploadService.ImportAppServersFromCSV)).Event;
            AppServerImportEventArgs eventArgs = importEvent.EventArgs ?? throw new AssertionException("Missing app server import event args.");

            Assert.Multiple(() =>
            {
                Assert.That(eventArgs.Errors.Single(error => error.MessageType == MessageType.Warning).Message, Is.EqualTo("E5424: Remark"));
                Assert.That(eventArgs.Errors.Any(error => error.Message == "E5423"), Is.False);
                Assert.That(eventArgs.Errors.Any(error => error.Message?.Contains("owner_appservertype_notfound") == true), Is.True);
            });
        }

        /// <summary>
        /// The labels are written after the app servers were saved: a failure there is reported as an error of the upload
        /// instead of ending it without result.
        /// </summary>
        [Test]
        public async Task ImportLabels_FailingLabelRead_IsReportedAsUploadError()
        {
            MockApiConnection apiConnection = new();
            apiConnection.AsSub()
                .SendQueryAsync<List<OwnerNetworkLabel>>(LabellingQueries.getOwnerNetworkLabels, Arg.Any<object>())
                .Returns(Task.FromException<List<OwnerNetworkLabel>>(new InvalidOperationException("simulated read failure")));
            using TestMiddlewareClient middlewareClient = new();
            SimulatedUserConfig userConfig = new() { ModAppServerTypes = JsonSerializer.Serialize(new List<AppServerType> { new() { Id = 1, Name = "TypeA" } }) };
            FileUploadService service = new(apiConnection.AsSub(), userConfig, middlewareClient, kAllowedFileFormats, new RecordingEventMediator());
            CSVAppServerImportModel appServer = new() { AppServerName = "Server1", AppID = "App1", Labels = [new() { Key = "Stage", Value = "Prod" }] };
            List<(long, int, CSVAppServerImportModel)> uploadedAppServers = [(1, 5, appServer)];
            List<CSVFileUploadErrorModel> errors = [];
            MethodInfo importLabels = typeof(FileUploadService).GetMethod("ImportLabels", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(FileUploadService).FullName, "ImportLabels");

            bool labelsChanged = await (Task<bool>)importLabels.Invoke(service, [uploadedAppServers, errors])!;

            CSVFileUploadErrorModel error = errors.Single();
            Assert.Multiple(() =>
            {
                Assert.That(labelsChanged, Is.False);
                Assert.That(error.MessageType, Is.EqualTo(MessageType.Error));
                Assert.That(error.Message, Is.EqualTo("E5425"));
                Assert.That(error.InternalException, Is.TypeOf<InvalidOperationException>());
            });
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task ImportAppServersFromCsv_AuditsTheUploadWithTheUser()
        {
            RecordingEventMediator mediator = new();
            using TestMiddlewareClient middlewareClient = new();
            FileUploadService service = CreateService(mediator, middlewareClient);
            await service.ReadFileToBytes(CreateInputFileChangeEventArgs("apps.csv", "text/csv", Encoding.UTF8.GetBytes(kValidImportCsv), kValidImportCsv.Length));

            string log = await CaptureLog(() => service.ImportAppServersFromCSV("apps.csv"));

            Assert.That(log, Does.Contain("Imported app servers from apps.csv: 0 line(s) stored, 3 error(s), 0 warning(s), labels unchanged. "
                + "Errors: E5423; owner_appservertype_notfound At: Server2/App2; E5422 by User: tester (DN: uid=tester,ou=people,dc=example,dc=com)"));
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task ImportAppServersFromCsv_AuditsOnOneLineAndCapsTheListedErrors()
        {
            List<string> lines = ["App-Server-Name;External-App-ID;App-Server-Typ;App-IP-Address-Range"];
            lines.AddRange(Enumerable.Range(1, 12).Select(index => $"Server{index};App{index};MissingType;10.0.0.{index}/32"));
            byte[] csvBytes = Encoding.UTF8.GetBytes(string.Join(Environment.NewLine, lines));
            RecordingEventMediator mediator = new();
            using TestMiddlewareClient middlewareClient = new();
            FileUploadService service = CreateService(mediator, middlewareClient);
            await service.ReadFileToBytes(CreateInputFileChangeEventArgs("apps.csv", "text/csv", csvBytes, csvBytes.Length));

            string log = await CaptureLog(() => service.ImportAppServersFromCSV("apps\nforged line.csv"));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("Imported app servers from apps forged line.csv: 0 line(s) stored, 12 error(s), 0 warning(s)"));
                Assert.That(log, Does.Contain("owner_appservertype_notfound At: Server10/App10 (+2 more) by User: tester"));
                Assert.That(log, Does.Not.Contain("Server11/App11"));
            });
        }

        [Test]
        public async Task ImportAppServersFromCsv_AcceptsSpacesAroundRangeSeparator()
        {
            string csv = string.Join(Environment.NewLine,
            [
                "App-Server-Name,External-App-ID,App-Server-Typ,App-IP-Address-Range",
                "Server1,App1,TypeA,10.0.0.1 - 10.0.0.2"
            ]);
            RecordingEventMediator mediator = new();
            using TestMiddlewareClient middlewareClient = new();
            FileUploadService service = CreateService(mediator, middlewareClient);
            byte[] csvBytes = Encoding.UTF8.GetBytes(csv);
            await service.ReadFileToBytes(CreateInputFileChangeEventArgs("apps.csv", "text/csv", csvBytes, csvBytes.Length));

            await service.ImportAppServersFromCSV("apps.csv");

            AppServerImportEvent importEvent = (AppServerImportEvent)mediator.PublishedEvents
                .Last(eventItem => eventItem.Name == nameof(FileUploadService.ImportAppServersFromCSV)).Event;
            AppServerImportEventArgs eventArgs = importEvent.EventArgs
                ?? throw new AssertionException("Missing app server import event args.");

            Assert.Multiple(() =>
            {
                Assert.That(eventArgs.Errors.Select(error => error.Message), Does.Not.Contain("E5423"));
                Assert.That(eventArgs.Errors.Any(error => error.Message?.Contains("owner_appserver_notfound") == true), Is.True);
            });
        }

        [Test]
        public async Task ImportMatrix_PublishesMiddlewareSuccess()
        {
            RecordingEventMediator mediator = new();
            using TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.OK, JsonSerializer.Serialize("Ok: imported")));
            FileUploadService service = CreateService(mediator, middlewareClient);
            await service.ReadFileToBytes(CreateInputFileChangeEventArgs("matrix.csv", "text/csv", Encoding.UTF8.GetBytes("matrix-data"), "matrix-data".Length));

            await service.ImportMatrix("matrix.csv");

            FileUploadEvent importEvent = (FileUploadEvent)mediator.PublishedEvents.Last(eventItem => eventItem.Name == nameof(FileUploadService.ImportMatrix)).Event;
            FileUploadEventArgs eventArgs = importEvent.EventArgs ?? throw new AssertionException("Missing file upload event args.");

            Assert.Multiple(() =>
            {
                Assert.That(mediator.PublishedEvents.Any(eventItem => eventItem.Name == nameof(FileUploadService.ImportMatrix)), Is.True);
                Assert.That(eventArgs.Success, Is.True);
                Assert.That(eventArgs.Data, Is.EqualTo("Ok: imported"));
            });
        }

        [Test]
        public async Task ImportMatrix_PublishesMiddlewareError()
        {
            RecordingEventMediator mediator = new();
            using TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.InternalServerError, JsonSerializer.Serialize("middleware failed")));
            FileUploadService service = CreateService(mediator, middlewareClient);
            await service.ReadFileToBytes(CreateInputFileChangeEventArgs("matrix.csv", "text/csv", Encoding.UTF8.GetBytes("matrix-data"), "matrix-data".Length));

            await service.ImportMatrix("matrix.csv");

            FileUploadEvent importEvent = (FileUploadEvent)mediator.PublishedEvents.Last(eventItem => eventItem.Name == nameof(FileUploadService.ImportMatrix)).Event;
            FileUploadEventArgs eventArgs = importEvent.EventArgs ?? throw new AssertionException("Missing file upload event args.");

            Assert.Multiple(() =>
            {
                Assert.That(eventArgs.Success, Is.False);
                Assert.That((string?)eventArgs.Data, Is.EqualTo("middleware failed"));
            });
        }

        [Test]
        public void GetResponseMessage_ReturnsErrorMessage_WhenPresent()
        {
            string? message = InvokeGetResponseMessage(new RestResponse<string>(new RestRequest())
            {
                ErrorMessage = "middleware failed",
                Content = "\"ignored\""
            });

            Assert.That(message, Is.EqualTo("middleware failed"));
        }

        [Test]
        public void GetResponseMessage_ReturnsNull_WhenContentIsEmpty()
        {
            string? message = InvokeGetResponseMessage(new RestResponse<string>(new RestRequest())
            {
                Content = ""
            });

            Assert.That(message, Is.Null);
        }

        [Test]
        public void GetResponseMessage_DeserializesJsonStringContent()
        {
            string? message = InvokeGetResponseMessage(new RestResponse<string>(new RestRequest())
            {
                Content = JsonSerializer.Serialize("middleware failed")
            });

            Assert.That(message, Is.EqualTo("middleware failed"));
        }

        [Test]
        public void GetResponseMessage_ReturnsNull_WhenContentIsJsonNull()
        {
            string? message = InvokeGetResponseMessage(new RestResponse<string>(new RestRequest())
            {
                Content = "null"
            });

            Assert.That(message, Is.Null);
        }

        [Test]
        public void GetResponseMessage_ReturnsFallbackMessage_WhenContentIsNotJson()
        {
            string? message = InvokeGetResponseMessage(new RestResponse<string>(new RestRequest())
            {
                Content = "<html><body>Internal Server Error</body></html>"
            });

            Assert.That(message, Is.EqualTo("file_upload_failed"));
        }

        private static FileUploadService CreateService(RecordingEventMediator mediator, TestMiddlewareClient middlewareClient)
        {
            SimulatedUserConfig userConfig = new()
            {
                ModNamingConvention = "{}",
                ModAppServerTypes = JsonSerializer.Serialize(new List<AppServerType> { new AppServerType { Id = 1, Name = "TypeA" } })
            };
            userConfig.User.Name = "tester";
            userConfig.User.Dn = "uid=tester,ou=people,dc=example,dc=com";

            MockApiConnection apiConnection = new();
            return new FileUploadService(apiConnection.AsSub(), userConfig, middlewareClient, kAllowedFileFormats, mediator);
        }

        /// <summary>
        /// Runs the action and returns everything written to the console meanwhile, which includes the log.
        /// </summary>
        private static async Task<string> CaptureLog(Func<Task> action)
        {
            TextWriter originalOut = Console.Out;
            using StringWriter capturedOut = new();
            Console.SetOut(capturedOut);
            try
            {
                await action();
            }
            finally
            {
                Console.SetOut(originalOut);
            }
            return capturedOut.ToString();
        }

        private static ReadOnlyMemory<byte> GetLogoBytes()
        {
            return Encoding.UTF8.GetBytes(kLogoText);
        }

        private static InputFileChangeEventArgs CreateInputFileChangeEventArgs(string fileName, string contentType, ReadOnlyMemory<byte> content, long size)
        {
            TestBrowserFile browserFile = new(fileName, contentType, content, size);
            return new InputFileChangeEventArgs([browserFile]);
        }

        private static string? InvokeGetResponseMessage(RestResponse<string> response)
        {
            using TestMiddlewareClient middlewareClient = new();
            return InvokeGetResponseMessage(CreateService(new RecordingEventMediator(), middlewareClient), response);
        }

        private static string? InvokeGetResponseMessage(FileUploadService service, RestResponse<string> response)
        {
            MethodInfo method = typeof(FileUploadService).GetMethod("GetResponseMessage", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(FileUploadService).FullName, "GetResponseMessage");

            object?[] invokeArgs = new object?[] { response };
            return (string?)method.Invoke(service, invokeArgs);
        }

        private sealed class TestBrowserFile : IBrowserFile
        {
            private readonly ReadOnlyMemory<byte> content;

            public TestBrowserFile(string name, string contentType, ReadOnlyMemory<byte> content, long size)
            {
                Name = name;
                ContentType = contentType;
                this.content = content;
                Size = size;
            }

            public string Name { get; }
            public DateTimeOffset LastModified { get; } = DateTimeOffset.UtcNow;
            public long Size { get; }
            public string ContentType { get; }

            public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default)
            {
                return new MemoryStream(content.ToArray(), writable: false);
            }
        }

    }
}
