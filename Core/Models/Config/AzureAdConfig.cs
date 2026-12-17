using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace D365Assistant.Core.Models.Config
{
    public class AzureAdConfig
    {
        public const string Interactive = "Interactive"; // login no navegador
        public const string DeviceFlow = "DeviceFlow";   // código digitado no navegador

        /// <summary>Vazio = a organização da conta que entrar.</summary>
        public string TenantId { get; set; } = string.Empty;
        public string ClientId { get; set; } = string.Empty;
        public string AuthMode {  get; set; } = Interactive;
    }
}
