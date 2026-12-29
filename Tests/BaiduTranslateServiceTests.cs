using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Services.Translation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class BaiduTranslateServiceTests
    {
        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) => _handler = handler;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(_handler(request));
        }

        private static Dictionary<string, string> ParseForm(string body)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = pair.IndexOf('=');
                var key = idx >= 0 ? pair.Substring(0, idx) : pair;
                var value = idx >= 0 ? pair.Substring(idx + 1) : "";
                map[WebUtility.UrlDecode(key)] = WebUtility.UrlDecode(value);
            }
            return map;
        }

        [TestMethod]
        public void BuildSign_MatchesBaiduDocumentationExample()
        {
            // Official doc example: appid=2015063000000001, q=apple, salt=1435660288, key=12345678
            Assert.AreEqual("f89f9594663708c1605f3d736d01d2d4",
                BaiduTranslateService.BuildSign("2015063000000001", "apple", "1435660288", "12345678"));
        }

        [TestMethod]
        public void LanguageMapping_UsesBaiduCodes()
        {
            Assert.AreEqual("auto", BaiduTranslateService.ToBaiduLanguage("auto", true));
            Assert.AreEqual("zh", BaiduTranslateService.ToBaiduLanguage("zh-Hans", false));
            Assert.AreEqual("cht", BaiduTranslateService.ToBaiduLanguage("zh-Hant", false));
            Assert.AreEqual("en", BaiduTranslateService.ToBaiduLanguage("en", false));
            Assert.AreEqual("jp", BaiduTranslateService.ToBaiduLanguage("ja", false));
            Assert.AreEqual("kor", BaiduTranslateService.ToBaiduLanguage("ko", false));
            Assert.AreEqual("fra", BaiduTranslateService.ToBaiduLanguage("fr", false));
            Assert.AreEqual("spa", BaiduTranslateService.ToBaiduLanguage("es", false));
            Assert.AreEqual("vie", BaiduTranslateService.ToBaiduLanguage("vi", false));
            Assert.AreEqual("", BaiduTranslateService.ToBaiduLanguage("auto", false));
        }

        [TestMethod]
        public async Task TranslateAsync_PostsSignedFormAndParsesResult()
        {
            HttpRequestMessage seen = null;
            string seenBody = null;
            var http = new HttpClient(new StubHandler(request =>
            {
                seen = request;
                seenBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"from\":\"en\",\"to\":\"zh\",\"trans_result\":[{\"src\":\"hello\",\"dst\":\"你好\"}]}", Encoding.UTF8, "application/json")
                };
            }));
            var service = new BaiduTranslateService(http);
            var config = new TranslationProviderConfig
            {
                Id = "bd1", Name = "百度翻译", Kind = TranslationProviderKind.BaiduTranslate,
                BaseUrl = BaiduTranslateService.DefaultEndpoint, AppId = "2015063000000001", ApiKey = "12345678"
            };
            var result = await service.TranslateAsync(
                new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" },
                config, CancellationToken.None);

            Assert.IsTrue(result.Success, result.ErrorMessage);
            Assert.AreEqual("你好", result.Text);
            Assert.AreEqual("en", result.DetectedLanguage);
            Assert.AreEqual(HttpMethod.Post, seen!.Method);
            Assert.AreEqual(BaiduTranslateService.DefaultEndpoint, seen.RequestUri!.ToString());
            Assert.AreEqual("application/x-www-form-urlencoded", seen.Content!.Headers.ContentType!.MediaType);
            var form = ParseForm(seenBody!);
            Assert.AreEqual("hello", form["q"]);
            Assert.AreEqual("en", form["from"]);
            Assert.AreEqual("zh", form["to"]);
            Assert.AreEqual("2015063000000001", form["appid"]);
            Assert.IsFalse(string.IsNullOrEmpty(form["salt"]));
            Assert.AreEqual(BaiduTranslateService.BuildSign("2015063000000001", "hello", form["salt"], "12345678"), form["sign"]);
        }

        [TestMethod]
        public async Task TranslateAsync_MapsBaiduErrorCodes()
        {
            async Task<TranslationResult> Run(string json)
            {
                var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                }));
                var service = new BaiduTranslateService(http);
                var config = new TranslationProviderConfig
                {
                    Id = "bd1", Name = "百度翻译", Kind = TranslationProviderKind.BaiduTranslate,
                    BaseUrl = BaiduTranslateService.DefaultEndpoint, AppId = "app", ApiKey = "key"
                };
                return await service.TranslateAsync(
                    new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" },
                    config, CancellationToken.None);
            }

            var badSign = await Run("{\"error_code\":\"54001\",\"error_msg\":\"Invalid Sign\"}");
            Assert.IsFalse(badSign.Success);
            Assert.AreEqual(TranslationErrorKind.Auth, badSign.ErrorKind);
            StringAssert.Contains(badSign.ErrorMessage, "54001");

            var limited = await Run("{\"error_code\":\"54003\",\"error_msg\":\"Access Limit\"}");
            Assert.AreEqual(TranslationErrorKind.RateLimited, limited.ErrorKind);
            Assert.AreEqual(60, limited.RetryAfterSeconds);

            var noBalance = await Run("{\"error_code\":\"54004\",\"error_msg\":\"Insufficient Balance\"}");
            Assert.AreEqual(TranslationErrorKind.Quota, noBalance.ErrorKind);
            Assert.AreEqual(3600, noBalance.RetryAfterSeconds);

            var missingParam = await Run("{\"error_code\":\"54000\",\"error_msg\":\"Missing Parameter\"}");
            Assert.AreEqual(TranslationErrorKind.Configuration, missingParam.ErrorKind);
        }

        [TestMethod]
        public void ProviderRegistry_SupportsBaiduAndPresetIsActive()
        {
            Assert.IsTrue(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.BaiduTranslate));
            var preset = TranslationProviderPresets.Find("baidu-fanyi");
            Assert.IsNotNull(preset);
            Assert.IsFalse(preset!.IsReserved, "Baidu Translate is now a supported dedicated protocol");
            var config = TranslationProviderPresets.CreateConfig("baidu-fanyi");
            Assert.AreEqual(TranslationProviderKind.BaiduTranslate, config.Kind);
            Assert.AreEqual(BaiduTranslateService.DefaultEndpoint, config.BaseUrl);
            var service = new TranslationProviderFactory().Create(TranslationProviderKind.BaiduTranslate);
            Assert.IsInstanceOfType(service, typeof(BaiduTranslateService));
            config.AppId = "app";
            config.ApiKey = "key";
            Assert.IsNull(TranslationProviderFactory.Validate(config));
            config.AppId = "";
            Assert.IsNotNull(TranslationProviderFactory.Validate(config));
        }

        [TestMethod]
        public void ProviderRow_BaiduShowsAppIdAndKeyOnly()
        {
            var row = new TranslationProviderRow { Kind = TranslationProviderKind.BaiduTranslate };
            Assert.IsTrue(row.ShowsAppId);
            Assert.IsTrue(row.ShowsApiKey);
            Assert.IsFalse(row.ShowsApiFormat);
            Assert.IsFalse(row.ShowsModel);
            Assert.IsFalse(row.ShowsStreaming);
            Assert.IsFalse(row.ShowsSecondarySecret);
            Assert.IsFalse(row.ShowsRegion);
            Assert.IsFalse(row.ShowsEmail);
            Assert.IsTrue(row.ShowsExtraHeaders);
            Assert.AreEqual(BaiduTranslateService.DefaultEndpoint, row.BaseUrl);
            Assert.AreEqual("Baidu Translate", row.KindLabel);
        }
    }
}
