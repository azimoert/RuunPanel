// Test editing and validating workflow inputs. Compare the prepared request with the original parameter
// values.

using System.Globalization;
using System.Text.Json.Nodes;

namespace AIControlPanel.Services;

internal sealed record GenerationParameter(string Id,string Type,string Field,string Label,string Hint,
    string Original,decimal Min,decimal Max,int Step,string[]? Options)
{
    public string Key=>Id+"/"+Type+"/"+Field;
    // Normalize input to a valid numeric value within specified bounds and formatting.
    public string Normalize(string input)
    {
        if(Options!=null)
        {
            if(!Options.Contains(input)) throw new InvalidDataException($"{Label} · недоступное значение.");
            return input;
        }
        var text=input.Trim().Replace(',','.');
        if(!decimal.TryParse(text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number)
           || number<Min || number>Max || (Step>0 && (number-Min)%Step!=0))
            throw new InvalidDataException($"{Label} · от {Min} до {Max}"+(Step>0 ? $", шаг {Step}" : ""));
        return number.ToString("0.############################",CultureInfo.InvariantCulture);
    }
}

internal static class GenerationParameters
{
    // Describe parameters from a graph by parsing nodes and extracting fields with labels and options.
    internal static List<GenerationParameter> Describe(JsonObject graph)
    {
        var result=new List<GenerationParameter>();
        foreach(var (id,node) in graph)
        {
            if(node is not JsonObject obj || obj["inputs"] is not JsonObject args ||
               obj["class_type"]?.ToString() is not string type) continue;
            // Add a parameter to the list if it has a valid value and matches expected types or options.
            void Add(string field,string label,string hint,decimal min=0,decimal max=0,int step=0,string[]? options=null)
            {
                if(args[field] is not JsonValue literal) return;
                var original=literal.ToString();
                if(options!=null) options=options.Append(original).Distinct().ToArray();
                result.Add(new(id,type,field,label,hint,original,min,max,step,options));
            }
            switch(type)
            {
                case "KSampler":
                    Add("seed","Seed","Начальное число для шума. Новый Seed выбирается один раз.",0,ulong.MaxValue,1);
                    Add("steps","Шаги","Больше шагов увеличивает время обработки.",1,10000,1);
                    Add("cfg","CFG","Сила влияния запроса. Высокое значение может исказить результат.",0,100);
                    Add("denoise","Denoise","Доля процесса шумоподавления от 0 до 1.",0,1);
                    Add("sampler_name","Сэмплер","Алгоритм выборки.",options:["euler","euler_ancestral","heun","dpmpp_2m","dpmpp_2m_sde","dpmpp_sde","er_sde","ddim","uni_pc","uni_pc_bh2","lcm"]);
                    Add("scheduler","Планировщик","Распределение шума по шагам.",options:["simple","normal","karras","exponential","sgm_uniform","ddim_uniform","beta","linear_quadratic","kl_optimal"]);
                    break;
                case "EmptyLatentImage":
                case "EmptyFlux2LatentImage":
                case "Wan22ImageToVideoLatent":
                    var grid=type switch {"EmptyLatentImage"=>8,"EmptyFlux2LatentImage"=>16,_=>32};
                    Add("width","Ширина, px",$"Кратно {grid}.",grid,16384,grid);
                    Add("height","Высота, px",$"Кратно {grid}.",grid,16384,grid);
                    if(type=="Wan22ImageToVideoLatent")
                        Add("length","Кадры","Для Wan допустимы 1, 5, 9, 13 и далее с шагом 4.",1,16381,4);
                    else
                        Add("batch_size","Размер пакета","Параллельные результаты увеличивают расход памяти.",1,4096,1);
                    break;
                case "CreateVideo": Add("fps","Кадров в секунду","Скорость воспроизведения видео.",1,120); break;
                case "ModelSamplingSD3": Add("shift","Shift","Сдвиг расписания шума.",0,100); break;
                case "ReferenceMultiLatent":
                    if(args["resolution.megapixels"] is JsonValue)
                    {
                        Add("resolution","Размер референса","keep resolution сохраняет входной размер, resize использует мегапиксели.",options:["resize","keep resolution"]);
                        Add("resolution.megapixels","Мегапиксели","Целевая площадь при resize с сохранением пропорций.",0.01m,16);
                    }
                    break;
            }
        }
        return result;
    }

    // Calculate frame count from duration and FPS, enforcing limits and rounding rules.
    internal static int Frames(decimal seconds,decimal fps)
    {
        if(fps<1 || fps>120 || seconds<=0 || seconds>16381/fps)
            throw new InvalidDataException("Проверьте длительность и FPS. Максимум 16 381 кадр.");
        return 1+4*(int)Math.Max(0,Math.Round((seconds*fps-1)/4,MidpointRounding.AwayFromZero));
    }

    // Apply parameter edits to a graph, updating inputs and handling resolution-related changes.
    internal static string[] Apply(JsonObject graph,Dictionary<string,string> edits)
    {
        if(edits.Count==0) return [];
        var fields=Describe(graph).ToDictionary(p=>p.Key);
        var notes=new List<string>();
        foreach(var (key,value) in edits)
        {
            if(!fields.TryGetValue(key,out var p))
                throw new InvalidDataException("Изменился workflow. Сбросьте параметры · "+key);
            if(p.Field=="resolution.megapixels" &&
                edits.GetValueOrDefault(p.Id+"/"+p.Type+"/resolution")=="keep resolution") continue;
            var normalized=p.Normalize(value);
            var inputs=graph[p.Id]!["inputs"]!.AsObject();
            inputs[p.Field]=p.Options!=null ? JsonValue.Create(normalized) : JsonNode.Parse(normalized);
            notes.Add($"{p.Label} · {normalized}");
        }
        foreach(var p in fields.Values.Where(p=>p.Field=="resolution"))
        {
            var args=graph[p.Id]!["inputs"]!.AsObject();
            if(args["resolution"]?.ToString()=="keep resolution") args.Remove("resolution.megapixels");
        }
        return ["Параметры · "+string.Join(", ",notes)];
    }
}
