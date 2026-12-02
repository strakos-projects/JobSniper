using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace JobSniper.Plugins
{
    // Class for passing data from the web to our application
    public class JobDataEventArgs : EventArgs
    {
        public string Url { get; set; } = "";
        public string JobText { get; set; } = "";
        public string CompanyName { get; set; } = "";
        public string JobTitle { get; set; } = "";
    }

    public class LogApplicationRequest
    {
        public string Url { get; set; } = "";
        public string Company { get; set; } = "";
        public string Title { get; set; } = "";
        public string CvId { get; set; } = "";
        public string CvLabel { get; set; } = "";
        public string Note { get; set; } = "";
        public string JobText { get; set; } = "";
    }

    public class OpenCvRequest
    {
        public string CvId { get; set; } = "";
        public string Mode { get; set; } = "select";
        public string Url { get; set; } = "";
        public string Company { get; set; } = "";
        public string Title { get; set; } = "";
    }

    public class ExportCvPdfRequest
    {
        public string CvId { get; set; } = "";
        public string Url { get; set; } = "";
        public string Company { get; set; } = "";
        public string Title { get; set; } = "";
        public string JobText { get; set; } = "";
    }

    public class BrowserBridge
    {
        public Action<string>? OnLogRequested;
        private readonly HttpListener _listener;
        private bool _isRunning = false;
        public readonly int _port;

        public event EventHandler<JobDataEventArgs>? OnDataReceived;

        // Legacy + V2 delegates
        public Func<string, object>? OnCheckUrl;
        public Func<string, string, string, object>? OnCheckUrlV2;
        public Func<string, string, object>? OnSaveEvaluation;
        public Func<string, object>? OnDeleteEvaluation;
        public Func<string, string, object>? OnLocalEvaluationRequested;
        public Func<string, string, string, string, object>? OnDataReceivedAsync;

        // New Lean Workflow delegates
        public Func<LogApplicationRequest, object>? OnLogApplication;
        public Func<OpenCvRequest, object>? OnOpenCv;
        public Func<ExportCvPdfRequest, object>? OnExportCvPdf;
        public Func<string, string, string, object>? OnOpenArchive;

        public BrowserBridge(int port = 55055)
        {
            _port = port;
            _listener = new HttpListener();

            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/jobsniper/");
            _listener.Prefixes.Add($"http://localhost:{_port}/jobsniper/");
        }

        public void Start()
        {
            if (_isRunning) return;

            try
            {
                _listener.Start();
                _isRunning = true;

                Task.Run(() => ListenLoop());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[BrowserBridge] Cannot start server on port {_port}. Error: {ex.Message}");
            }
        }

        public void Stop()
        {
            _isRunning = false;
            if (_listener.IsListening)
            {
                _listener.Stop();
                _listener.Close();
            }
        }

        private void ListenLoop()
        {
            while (_isRunning)
            {
                try
                {
                    var context = _listener.GetContext();
                    Task.Run(() => ProcessRequest(context));
                }
                catch (HttpListenerException)
                {
                    // Thrown during standard listener shutdown, can be ignored
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[BrowserBridge] Error processing request: {ex.Message}");
                }
            }
        }

        private static string GetJsonString(JsonElement root, string propName)
        {
            if (root.TryGetProperty(propName, out var el) && el.ValueKind == JsonValueKind.String)
                return el.GetString() ?? "";
            return "";
        }

        private void ProcessRequest(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;

            response.AppendHeader("Access-Control-Allow-Origin", "*");
            response.AppendHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
            response.AppendHeader("Access-Control-Allow-Headers", "Content-Type");

            if (request.HttpMethod == "OPTIONS")
            {
                response.StatusCode = 200;
                response.Close();
                return;
            }

            string absolutePath = request.Url?.AbsolutePath.TrimEnd('/') ?? "";

            // Healthcheck endpoint
            if (request.HttpMethod == "GET" && absolutePath.EndsWith("/ping"))
            {
                SendJsonResponse(response, 200, "{\"running\":true,\"version\":\"2.0\"}");
                return;
            }

            if (request.HttpMethod == "POST")
            {
                try
                {
                    using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
                    string json = reader.ReadToEnd();
                    using JsonDocument doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
                    var root = doc.RootElement;

                    OnLogRequested?.Invoke($"[Bridge] POST {absolutePath}");

                    // ROUTA 1: Kontrola URL + CRM stav + dostupná CV
                    if (absolutePath.EndsWith("/check-url"))
                    {
                        string url = GetJsonString(root, "url");
                        string company = GetJsonString(root, "company");
                        string title = GetJsonString(root, "title");

                        object result = OnCheckUrlV2 != null
                            ? OnCheckUrlV2.Invoke(url, company, title)
                            : (OnCheckUrl?.Invoke(url) ?? new { isMatch = false });

                        SendJsonResponse(response, 200, JsonSerializer.Serialize(result));
                    }
                    // ROUTA 2: 1-klik zápis odeslané přihlášky do CRM + archivace
                    else if (absolutePath.EndsWith("/log-application"))
                    {
                        var req = new LogApplicationRequest
                        {
                            Url = GetJsonString(root, "url"),
                            Company = GetJsonString(root, "company"),
                            Title = GetJsonString(root, "title"),
                            CvId = GetJsonString(root, "cvId"),
                            CvLabel = GetJsonString(root, "cvLabel"),
                            Note = GetJsonString(root, "note"),
                            JobText = GetJsonString(root, "jobText")
                        };

                        if (OnLogApplication != null)
                        {
                            object result = OnLogApplication.Invoke(req);
                            SendObjectWithStatus(response, result);
                        }
                        else
                        {
                            SendJsonResponse(response, 500, "{\"success\":false,\"message\":\"CRM log handler není připojen.\"}");
                        }
                    }
                    // ROUTA 2b: Otevřít archivní složku inzerátu v 02_Odeslano_AI3
                    else if (absolutePath.EndsWith("/open-archive"))
                    {
                        string url = GetJsonString(root, "url");
                        string company = GetJsonString(root, "company");
                        string title = GetJsonString(root, "title");

                        if (OnOpenArchive != null)
                        {
                            object result = OnOpenArchive.Invoke(url, company, title);
                            SendObjectWithStatus(response, result);
                        }
                        else
                        {
                            SendJsonResponse(response, 500, "{\"success\":false,\"message\":\"OpenArchive handler není připojen.\"}");
                        }
                    }
                    // ROUTA 3: Otevřít složku / označit PDF soubor nebo zkopírovat cestu CV
                    else if (absolutePath.EndsWith("/open-cv"))
                    {
                        string mode = GetJsonString(root, "mode");
                        if (string.IsNullOrWhiteSpace(mode)) mode = "select";

                        var req = new OpenCvRequest
                        {
                            CvId = GetJsonString(root, "cvId"),
                            Mode = mode,
                            Url = GetJsonString(root, "url"),
                            Company = GetJsonString(root, "company"),
                            Title = GetJsonString(root, "title")
                        };

                        if (OnOpenCv != null)
                        {
                            object result = OnOpenCv.Invoke(req);
                            SendObjectWithStatus(response, result);
                        }
                        else
                        {
                            SendJsonResponse(response, 500, "{\"success\":false,\"message\":\"OpenCv handler není připojen.\"}");
                        }
                    }
                    // ROUTA 3b: Export vybraného nebo upraveného CV do klikatelného PDF ve složce firmy/pozice
                    else if (absolutePath.EndsWith("/export-cv-pdf"))
                    {
                        var req = new ExportCvPdfRequest
                        {
                            CvId = GetJsonString(root, "cvId"),
                            Url = GetJsonString(root, "url"),
                            Company = GetJsonString(root, "company"),
                            Title = GetJsonString(root, "title"),
                            JobText = GetJsonString(root, "jobText")
                        };

                        if (OnExportCvPdf != null)
                        {
                            object result = OnExportCvPdf.Invoke(req);
                            SendObjectWithStatus(response, result);
                        }
                        else
                        {
                            SendJsonResponse(response, 500, "{\"success\":false,\"message\":\"ExportCvPdf handler není připojen.\"}");
                        }
                    }
                    // ROUTA 4: Uložení AI Hodnocení
                    else if (absolutePath.EndsWith("/save-eval"))
                    {
                        string url = GetJsonString(root, "url");
                        string evalText = GetJsonString(root, "evaluationText");

                        if (OnSaveEvaluation != null)
                        {
                            object result = OnSaveEvaluation.Invoke(url, evalText);
                            SendObjectWithStatus(response, result);
                        }
                        else
                        {
                            SendJsonResponse(response, 500, "{\"success\":false,\"message\":\"SaveEvaluation handler není připojen.\"}");
                        }
                    }
                    // ROUTA 5: Smazání AI Hodnocení
                    else if (absolutePath.EndsWith("/delete-eval"))
                    {
                        string url = GetJsonString(root, "url");

                        if (OnDeleteEvaluation != null)
                        {
                            object result = OnDeleteEvaluation.Invoke(url);
                            SendObjectWithStatus(response, result);
                        }
                        else
                        {
                            SendJsonResponse(response, 500, "{\"success\":false,\"message\":\"DeleteEvaluation handler není připojen.\"}");
                        }
                    }
                    // ROUTA 6: Spuštění lokálního AI (LM Studio)
                    else if (absolutePath.EndsWith("/local-eval"))
                    {
                        string url = GetJsonString(root, "url");
                        string text = GetJsonString(root, "text");

                        if (OnLocalEvaluationRequested != null)
                        {
                            object result = OnLocalEvaluationRequested.Invoke(url, text);
                            SendObjectWithStatus(response, result);
                        }
                        else
                        {
                            SendJsonResponse(response, 500, "{\"success\":false,\"message\":\"Backend did not handle the request.\"}");
                        }
                    }
                    // ROUTA 7: Hlavní akce workflow (lean_analyze, coach, custom_cv, ...)
                    else
                    {
                        string url = GetJsonString(root, "url");
                        string text = GetJsonString(root, "text");
                        string company = GetJsonString(root, "company");
                        string title = GetJsonString(root, "title");

                        if (OnDataReceivedAsync != null)
                        {
                            object result = OnDataReceivedAsync.Invoke(url, text, company, title);
                            SendObjectWithStatus(response, result);
                        }
                        else
                        {
                            var args = new JobDataEventArgs { Url = url, JobText = text, CompanyName = company, JobTitle = title };
                            OnDataReceived?.Invoke(this, args);
                            SendJsonResponse(response, 200, "{\"success\":true}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    string safeError = JsonSerializer.Serialize(new { success = false, status = "error", message = ex.Message });
                    SendJsonResponse(response, 500, safeError);
                }
            }
            else
            {
                response.StatusCode = 405;
                response.Close();
            }
        }

        private void SendObjectWithStatus(HttpListenerResponse response, object result)
        {
            string jsonResponse = JsonSerializer.Serialize(result);
            int statusCode = 200;
            try
            {
                using var doc = JsonDocument.Parse(jsonResponse);
                if (doc.RootElement.TryGetProperty("success", out var successProp) &&
                    successProp.ValueKind == JsonValueKind.False)
                {
                    statusCode = 400;
                }
            }
            catch
            {
                // Ignore parse fallback
            }

            SendJsonResponse(response, statusCode, jsonResponse);
        }

        private void SendJsonResponse(HttpListenerResponse response, int statusCode, string jsonBody)
        {
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";
            byte[] buffer = Encoding.UTF8.GetBytes(jsonBody);
            response.ContentLength64 = buffer.Length;
            response.OutputStream.Write(buffer, 0, buffer.Length);
            response.Close();
        }
    }
}
