namespace CraftPlanner;

/// <summary>
/// Textos da interface em inglês (padrão) e português (BR).
/// O texto-fonte do código é português; o dicionário traduz para inglês.
/// Para adicionar um texto: escreva o português no código, envolva em Loc.T(...) e inclua a linha aqui.
/// </summary>
public static class Loc
{
    public const string English = "en";
    public const string PortugueseBr = "pt-BR";

    /// <summary>Idioma atual. Definido a partir das Configurações.</summary>
    public static bool Portuguese { get; set; }

    public static void SetLanguage(string code) => Portuguese = code == PortugueseBr;

    /// <summary>Traduz um texto fixo escrito em português.</summary>
    public static string T(string pt) =>
        Portuguese ? pt : En.TryGetValue(pt, out var en) ? en : pt;

    /// <summary>Escolhe a versão do idioma atual para textos com valores dentro.</summary>
    public static string Pick(string pt, string en) => Portuguese ? pt : en;

    /// <summary>Nome de origem (inventário, baú da FC...). Os rótulos guardados em disco continuam em português.</summary>
    public static string Source(string label)
    {
        if (label.StartsWith("Retainer ", StringComparison.Ordinal))
            return Pick(label, "Retainer " + label["Retainer ".Length..]);
        return T(label);
    }

    /// <summary>
    /// Nome de lista para mostrar. Os nomes automáticos ("Minha lista", "Lista 2") seguem o idioma;
    /// os que o usuário digitou ficam como estão.
    /// </summary>
    public static string ListName(string name)
    {
        if (Portuguese)
            return name;
        if (name == "Minha lista")
            return "My list";
        return name.StartsWith("Lista ", StringComparison.Ordinal) && int.TryParse(name["Lista ".Length..], out var n)
            ? $"List {n}"
            : name;
    }

    private static readonly Dictionary<string, string> En = new()
    {
        ["  ·  tudo em mãos"] = "  ·  all in hand",
        [" (cópia)"] = " (copy)",
        ["1 produto"] = "1 product",
        ["Abre o Craft Planner."] = "Opens Craft Planner.",
        ["Clique para ver o inventário"] = "Click to view the inventory",
        ["Abrir no caderno de receitas"] = "Open in recipe book",
        ["Adicionado à lista"] = "Added to the list",
        ["Adicionado"] = "Added",
        ["Adicionar itens"] = "Add items",
        ["Adicionar"] = "Add",
        ["Adicione produtos à lista para ver os materiais necessários."] = "Add products to the list to see the materials you need.",
        ["Agrupar por categoria"] = "Group by category",
        ["Ajuste fino. Arraste e solte: o tamanho muda quando você solta."] = "Fine tuning. Drag and release: the size changes when you let go.",
        ["Apagar lista?"] = "Delete list?",
        ["Apagar lista"] = "Delete list",
        ["Apagar"] = "Delete",
        ["Aparência"] = "Appearance",
        ["Ardósia"] = "Slate",
        ["Armoury Chest"] = "Armoury Chest",
        ["Automática"] = "Automatic",
        ["Azul"] = "Blue",
        ["Barra lateral"] = "Sidebar",
        ["Baú da Free Company"] = "Free Company chest",
        ["Bolsas, cristais e itens à venda de cada retainer."] = "Bags, crystals and items for sale of each retainer.",
        ["Busque o produto final: receitas de qualquer job ou projetos do workshop da FC."] = "Search for the final product: recipes from any job or Free Company workshop projects.",
        ["Busque receitas ou projetos do workshop da FC (submarinos, airships, casas...)."] = "Search recipes or Free Company workshop projects (submarines, airships, houses...).",
        ["Busque um produto"] = "Search for a product",
        ["Cancelar"] = "Cancel",
        ["Carvão"] = "Charcoal",
        ["Ciano"] = "Cyan",
        ["Clique direito para mais opções"] = "Right-click for more options",
        ["Comece adicionando um produto"] = "Start by adding a product",
        ["Completa"] = "Full",
        ["Completo"] = "Complete",
        ["conectado"] = "connected",
        ["Confira o nome; a busca usa o idioma do jogo."] = "Check the name; search uses the game's language.",
        ["Conta itens dos seus alts (o que ficou em cache)."] = "Counts items on your alts (what was cached).",
        ["Copiar faltantes / total de cristais"] = "Copy missing / total crystals",
        ["Copiar nome"] = "Copy name",
        ["Copiar quantidade total de cristais"] = "Copy total crystal quantity",
        ["Copiar só o que falta"] = "Copy only what's missing",
        ["Copiar"] = "Copy",
        ["Cor de destaque"] = "Accent color",
        ["Cristais faltando"] = "Crystals missing",
        ["Cristais"] = "Crystals",
        ["Cálculo"] = "Calculation",
        ["Deixa o fundo da janela transparente para ver o jogo atrás."] = "Makes the window background transparent so you can see the game behind it.",
        ["Desconta o que o Craft Planner já encontrou no inventário e nos retainers."] = "Subtracts what Craft Planner already found in inventory and retainers.",
        ["Digite pelo menos 2 letras. Enter adiciona o primeiro resultado."] = "Type at least 2 letters. Enter adds the first result.",
        ["Duplicar"] = "Duplicate",
        ["em cache"] = "cached",
        ["Enorme"] = "Huge",
        ["Entre no jogo com um personagem; o inventário é lido automaticamente."] = "Log in with a character; inventory is read automatically.",
        ["Escolher outra cor"] = "Pick another color",
        ["Esconder completos"] = "Hide complete",
        ["Esconder prontos"] = "Hide ready",
        ["Esquecer esta fonte (ela volta quando você abrir de novo no jogo)"] = "Forget this source (it comes back when you open it in game again)",
        ["Esquecer este personagem"] = "Forget this character",
        ["Esquecer este retainer (volta quando você abrir de novo)"] = "Forget this retainer (it comes back when you open it again)",
        ["Exportar para o Artisan"] = "Export to Artisan",
        ["Faltantes"] = "Missing",
        ["Filtrar por nome..."] = "Filter by name...",
        ["Floresta"] = "Forest",
        ["Fontes contadas"] = "Counted sources",
        ["Fundo"] = "Background",
        ["Grafite"] = "Graphite",
        ["Grande"] = "Large",
        ["Intermediários"] = "Intermediates",

        ["Inventário"] = "Inventory",
        ["Itens intermediários (lingotes, tábuas, rebites...) aparecem aqui."] = "Intermediate items (ingots, lumber, rivets...) appear here.",
        ["Laranja"] = "Orange",
        ["Lista vazia"] = "Empty list",
        ["Listas"] = "Lists",
        ["Materiais faltando"] = "Materials missing",
        ["Materiais"] = "Materials",
        ["Meia-noite"] = "Midnight",
        ["Muda na hora e fica salvo."] = "Changes instantly and is saved.",
        ["Nada encontrado"] = "Nothing found",
        ["Nada para craftar no caminho"] = "No intermediates to craft",
        ["Nenhum cristal faltando."] = "No crystals missing.",
        ["Nenhum cristal"] = "No crystals",
        ["Nenhum intermediário para craftar."] = "No intermediates to craft.",
        ["Nenhum inventário lido ainda"] = "No inventory read yet",
        ["Nenhum item corresponde ao filtro."] = "No item matches the filter.",
        ["Nenhum material"] = "No materials",
        ["Nenhum produto final de receita faltando (projetos do workshop não entram)."] = "No final recipe product missing (workshop projects are not included).",
        ["Nome do item, ex.: Shark-class, Ingot, Grade 4..."] = "Item name, e.g.: Shark-class, Ingot, Grade 4...",
        ["Normal e premium."] = "Normal and premium.",
        ["Normal"] = "Normal",
        ["Nova lista"] = "New list",
        ["Não encontrado em nenhuma fonte rastreada."] = "Not found in any tracked source.",
        ["Não encontrado no inventário nem nos retainers"] = "Not found in inventory or retainers",
        ["nada faltando"] = "nothing missing",
        ["Onde o plugin procura seus itens."] = "Where the plugin looks for your items.",
        ["Opacidade da janela"] = "Window opacity",
        ["Opcional: copia os produtos finais que faltam, para o campo de itens finais (Final Items) da mesma importação."] = "Optional: copies the missing final products, for the Final Items field of the same import.",
        ["Os shards, crystals e clusters da lista aparecem aqui."] = "Shards, crystals and clusters from the list appear here.",
        ["ao vivo"] = "live",
        ["offline"] = "offline",
        ["agora"] = "now",
        ["outra"] = "other",
        ["Ouro"] = "Gold",
        ["Para o Teamcraft Buyer"] = "For Teamcraft Buyer",
        ["Pequeno"] = "Small",
        ["Planejador de crafts"] = "Crafting planner",
        ["Produtos finais"] = "Final products",
        ["produtos finais para o Artisan"] = "final products for Artisan",
        ["Produtos"] = "Products",
        ["Progresso dos materiais"] = "Materials progress",
        ["Pronto"] = "Ready",
        ["Quantidade"] = "Quantity",
        ["Receitas"] = "Recipes",
        ["Renomear lista"] = "Rename list",
        ["Renomear"] = "Rename",
        ["Restaurar padrão"] = "Restore default",
        ["Retainers, saddlebag e baú da FC só são lidos quando você os abre no jogo. Abra cada retainer uma vez na bell; o conteúdo fica salvo entre sessões."] = "Retainers, saddlebag and FC chest are only read when you open them in game. Open each retainer once at the bell; the contents are saved between sessions.",
        ["Retainers"] = "Retainers",
        ["Rosa"] = "Pink",
        ["Roxo"] = "Purple",
        ["Saddlebag do chocobo"] = "Chocobo saddlebag",
        ["Se você já tem os lingotes, o plugin não pede o minério deles."] = "If you already have the ingots, the plugin won't ask for their ore.",
        ["Shift + clique muda de 10 em 10"] = "Shift + click changes by 10",
        ["Somar todos os personagens"] = "Include all characters",
        ["Sínteses intermediárias"] = "Intermediate crafts",
        ["Só cristais"] = "Only crystals",
        ["Só ícones"] = "Icons only",
        ["Só materiais"] = "Only materials",
        ["Tamanho do texto e da interface"] = "Text and interface size",
        ["Tamanho"] = "Size",
        ["Tente remover os filtros de tipo ou job."] = "Try removing the type or job filters.",
        ["Todos os itens desta aba estão completos."] = "All items in this tab are complete.",
        ["tudo em mãos"] = "all in hand",
        ["Tudo certo por aqui"] = "All good here",
        ["Tudo que falta"] = "Everything missing",
        ["Tudo"] = "All",
        ["Usar intermediários que já tenho"] = "Use intermediates I already have",
        ["Ver no Garland Tools"] = "View on Garland Tools",
        ["Ver no Universalis (mercado)"] = "View on Universalis (market)",
        ["Verde"] = "Green",
        ["Vermelho"] = "Red",
        ["Vinho"] = "Wine",
        ["Vira só ícones quando a janela fica estreita."] = "Becomes icons only when the window is narrow.",
        ["Workshop da FC"] = "FC workshop",
        ["Útil para o workshop: materiais guardados no baú da FC."] = "Useful for the workshop: materials stored in the FC chest.",
        ["Baú da FC"] = "FC chest",
        ["Saddlebag"] = "Saddlebag",
        ["itens faltantes"] = "missing items",
        ["materiais faltantes"] = "missing materials",
        ["cristais faltantes"] = "missing crystals",
        ["cristais (quantidade total)"] = "crystals (total quantity)",
        ["intermediários para o Artisan"] = "intermediates for Artisan",
        ["nada para craftar"] = "nothing to craft",
        ["Outros"] = "Other",
        ["faltando"] = "missing",
        ["do total"] = "of total",
        ["materiais por unidade"] = "materials per unit",
        ["Remover da lista"] = "Remove from list",
        ["Idioma"] = "Language",
        ["Configurações"] = "Settings",
        ["Tudo é salvo automaticamente."] = "Everything is saved automatically.",
        ["Personagens e fontes lidas do jogo. Abra retainers, saddlebag e baú no jogo para atualizar."] = "Characters and sources read from the game. Open retainers, saddlebag and chest in game to refresh them.",
        ["Fontes, idioma e aparência"] = "Sources, language, look",
    };
}
