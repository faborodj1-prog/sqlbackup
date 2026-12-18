using Newtonsoft.Json;

namespace SqlBackupConfig
{
    public static class ConfigService
    {
        public static string ConfigPath =>
            Path.Combine(AppContext.BaseDirectory, "appsettings.json");

        public static AppSettings Carregar()
        {
            if (!File.Exists(ConfigPath))
                return new AppSettings();

            var json = File.ReadAllText(ConfigPath);
            // ObjectCreationHandling.Replace evita que Newtonsoft acumule itens nas listas
            // (DiasFull, DiasIncremental) que já têm valores default no construtor.
            return JsonConvert.DeserializeObject<AppSettings>(json,
                new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })
                ?? new AppSettings();
        }

        public static void Salvar(AppSettings settings)
        {
            var novo = Newtonsoft.Json.Linq.JObject.FromObject(settings);
            // Mescla sobre o arquivo existente para NÃO perder chaves que o modelo não conhece
            // (ex.: AlertaEspacoLivreGB, EspacoMinimoGB, limites de manutenção — vindos do monitor).
            if (File.Exists(ConfigPath))
            {
                try
                {
                    var existente = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(ConfigPath));
                    existente.Merge(novo, new Newtonsoft.Json.Linq.JsonMergeSettings
                    {
                        MergeArrayHandling    = Newtonsoft.Json.Linq.MergeArrayHandling.Replace,
                        MergeNullValueHandling = Newtonsoft.Json.Linq.MergeNullValueHandling.Merge,
                    });
                    novo = existente;
                }
                catch { /* arquivo ilegível: grava o modelo puro */ }
            }
            File.WriteAllText(ConfigPath, novo.ToString(Formatting.Indented));
        }
    }
}
