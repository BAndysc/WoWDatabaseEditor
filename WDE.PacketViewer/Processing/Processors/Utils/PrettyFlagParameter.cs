using WDE.Common.Parameters;
using WDE.Module.Attributes;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Processing.Processors.Utils;

[AutoRegister]
public class PrettyFlagParameter
{
    private ulong gameBuild;
    private IParameter<long> unitFlagsParameter;
    private IParameter<long> unitFlags2Parameter;
    private IParameter<long> FactionTemplateParameter;
    private IParameter<long> emoteParameter;
    private IParameter<long> npcFlagsParameter;
    private IParameter<long> gameobjectBytes1Parameter;
    private IParameter<long>[] unitBytesParameters = new IParameter<long>[3];
    private readonly IParameter<long> modelParameter;
    private readonly IParameter<long> objectName;
    private readonly IParameter<long> itemName;
    private readonly IParameter<long> gameObjectFlags;
    private readonly IParameter<long> gameobjectModel;
    private readonly IParameter<long> unitBytes0PostMop;
    private readonly IParameter<long> unitBytes0PreMop;
    private readonly IParameter<long> spellParameter;

    public PrettyFlagParameter(IParameterFactory parameterFactory)
    {
        unitFlagsParameter = parameterFactory.Factory("UnitFlagParameter");
        unitFlags2Parameter = parameterFactory.Factory("UnitFlags2Parameter");
        FactionTemplateParameter = parameterFactory.Factory("FactionTemplateParameter");
        emoteParameter = parameterFactory.Factory("EmoteParameter");
        npcFlagsParameter = parameterFactory.Factory("NpcFlagParameter");
        gameobjectModel = parameterFactory.Factory("GameObjectDisplayInfoParameter");
        gameobjectBytes1Parameter = parameterFactory.Factory("GameobjectBytes1Parameter");
        unitBytes0PostMop = parameterFactory.Factory("UnitBytes0PostMopParameter");
        unitBytes0PreMop = parameterFactory.Factory("UnitBytes0PreMopParameter");
        unitBytesParameters[1] = parameterFactory.Factory("UnitBytes1Parameter");
        unitBytesParameters[2] = parameterFactory.Factory("UnitBytes2Parameter");
        modelParameter = parameterFactory.Factory("CreatureModelDataParameter");
        objectName = parameterFactory.Factory("CreatureGameobjectNameParameter");
        itemName = parameterFactory.Factory("ItemParameter");
        gameObjectFlags = parameterFactory.Factory("GameObjectFlagParameter");
        spellParameter = parameterFactory.Factory("SpellParameter");
    }

    public void InitializeBuild(ulong gameBuild)
    {
        this.gameBuild = gameBuild;
    }
    
    public IParameter<long>? GetPrettyParameter(string field)
    {
        switch (field)
        {
            case UpdateFields.UnitVirtualItem:
            case UpdateFields.UnitVirtualItem + " + 1":
            case UpdateFields.UnitVirtualItem + " + 2":
            case UpdateFields.UnitVirtualItem + " + 3":
            case UpdateFields.UnitVirtualItem + " + 4":
            case UpdateFields.UnitVirtualItem + " + 5":
                return itemName;
            case UpdateFields.ObjectEntry:
                return objectName;
            case UpdateFields.UnitDisplayId:
            case UpdateFields.UnitNativeDisplayId:
                return modelParameter;
            case UpdateFields.UnitFaction:
            case UpdateFields.GameObjectFaction:
                return FactionTemplateParameter;
            case UpdateFields.GameObjectFlags:
                return gameObjectFlags;
            case UpdateFields.UnitFlags:
                return unitFlagsParameter;
            case UpdateFields.UnitFlags2:
                return unitFlags2Parameter;
            case UpdateFields.UnitNpcEmoteState:
                return emoteParameter;
            case UpdateFields.UnitNpcFlags:
                return npcFlagsParameter;
            case UpdateFields.UnitBytes0:
                return gameBuild >= 17359 ? unitBytes0PostMop : unitBytes0PreMop;
            case UpdateFields.UnitBytes1:
                return unitBytesParameters[1];
            case UpdateFields.UnitBytes2:
                return unitBytesParameters[2];
            case UpdateFields.GameObjectBytes1:
                return gameobjectBytes1Parameter;
            case UpdateFields.GameObjectDisplayId:
                return gameobjectModel;
            case UpdateFields.UnitCreatedBySpell:
                return spellParameter;
        }

        return null;
    }
}