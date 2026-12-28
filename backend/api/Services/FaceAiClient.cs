using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace PhotosFinder.Api.Services;

public sealed class FaceAiClient(HttpClient http, IConfiguration configuration)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(configuration["Ai:BaseUrl"]);

    public async Task<float[][]> GetEmbeddingsAsync(byte[] image, CancellationToken cancellationToken)
    {
        using var content = new MultipartFormDataContent();
        var imageContent = new ByteArrayContent(image);
        imageContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(imageContent, "file", "image.bin");
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/embeddings") { Content = content };
        var key = configuration["Ai:ApiKey"];
        if (!string.IsNullOrWhiteSpace(key)) request.Headers.Add("X-AI-API-KEY", key);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            string? detail = null;
            try
            {
                if (JsonDocument.Parse(body).RootElement.TryGetProperty("detail", out var value))
                    detail = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
            }
            catch (JsonException) { }
            throw new FaceAiException((int)response.StatusCode, detail);
        }
        var result = await response.Content.ReadFromJsonAsync<EmbeddingResponse>(cancellationToken: cancellationToken)
            ?? throw new FaceAiException(502);
        if (result.Embeddings.Any(vector => vector.Length != 512 || vector.Any(value => !float.IsFinite(value))))
            throw new FaceAiException(502);
        return result.Embeddings;
    }

    private sealed record EmbeddingResponse(float[][] Embeddings);
}

public sealed class FaceAiException(int statusCode, string? detail = null)
    : Exception(string.IsNullOrWhiteSpace(detail)
        ? $"The face-processing service could not process this image (HTTP {statusCode})."
        : $"The face-processing service could not process this image (HTTP {statusCode}): {detail}")
{
    public int StatusCode { get; } = statusCode;
}
