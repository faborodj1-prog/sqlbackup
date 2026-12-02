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
            var json = JsonConvert.SerializeObject(settings, Formatting.Indented);
            File.WriteAllText(ConfigPath, json);
        }
    }
}
