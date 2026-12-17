using System.Collections.Generic;
using FluentAssertions;
using NSubstitute;
using thebasics.Configs;
using thebasics.Extensions;
using thebasics.Models;
using thebasics.ModSystems.CharacterSheets;
using thebasics.ModSystems.CharacterSheets.Models;
using thebasics.ModSystems.ChatUiSystem;
using thebasics.ModSystems.ProximityChat;
using thebasics.ModSystems.ProximityChat.Models;
using thebasics.ModSystems.ProximityChat.Transformers;
using thebasics.Tests.Support;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace thebasics.Tests.ModSystems.CharacterSheets;

public class CharacterSheetSystemTests
{
    [Fact]
    public void BuilderRemoveSaveAndReaddInAnotherSessionDoesNotReconnectStoredAnswer()
    {
        EnsureLangInitialized();
        var player = CreatePlayer();
        var original = thebasics.ModSystems.AdminConfig.CharacterSheetFieldConfigAdmin.CreateBuilderEntry();
        original.Label = "First Impression";
        var config = CreateConfig();
        thebasics.ModSystems.AdminConfig.CharacterSheetFieldConfigAdmin.TryApplyEntries(config, new[] { original }, out _).Should().BeTrue();
        CreateSystem(player, config).SaveClientFields(player, CreateSaveRequest(original.Id, "Old answer")).Success.Should().BeTrue();
        var retained = thebasics.ModSystems.AdminConfig.CharacterSheetFieldConfigAdmin.CreateBuilderEntry();
        retained.Label = "Other field";
        thebasics.ModSystems.AdminConfig.CharacterSheetFieldConfigAdmin.TryApplyEntries(config, new[] { retained }, out _).Should().BeTrue();
        CreateSystem(player, config).SaveClientFields(player, CreateSaveRequest(retained.Id, "Other answer")).Success.Should().BeTrue();
        var newSession = thebasics.ModSystems.AdminConfig.CharacterSheetFieldConfigAdmin.BuildEntries(config);
        var recreated = thebasics.ModSystems.AdminConfig.CharacterSheetFieldConfigAdmin.CreateBuilderEntry();
        recreated.Label = original.Label;
        newSession.Add(recreated);
        thebasics.ModSystems.AdminConfig.CharacterSheetFieldConfigAdmin.TryApplyEntries(config, newSession, out _).Should().BeTrue();
        var view = CreateSystem(player, config).BuildClientView(player, new CharacterSheetOpenRequest { Mode = CharacterSheetOpenRequest.ModeOwn });
        view.Fields.Should().ContainSingle(field => field.FieldId == recreated.Id && field.Value == "");
        GetStoredSheetData(player).Fields.Should().Contain(field => field.FieldId == original.Id && field.Value == "Old answer");
    }

    [Fact]
    public void AutoOpenSubcommandChangesPreferenceWithoutUsingThePlayerLookup()
    {
        EnsureLangInitialized();
        var api = Substitute.For<ICoreServerAPI>();
        api.Side.Returns(EnumAppSide.Server);
        var chat = new Vintagestory.Common.ChatCommandApi(api);
        api.ChatCommands.Returns(chat);
        chat.GetOrCreate("thebasics").RequiresPrivilege(Privilege.chat)
            .HandleWith(_ => TextCommandResult.Success("root help"));
        var system = new CharacterSheetSystem { API = api, Config = new ModConfig() };
        typeof(CharacterSheetSystem).GetMethod("RegisterCommands", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(system, null);
        var player = new FakeServerPlayer { PrivilegeCheck = privilege => privilege == Privilege.chat };
        TextCommandResult? result = null;

        chat.Execute("thebasics", player, 0, "charsheetautoopen off", response => result = response);
        result!.Status.Should().Be(EnumCommandStatus.Success);
        player.GetModData(CharacterSheetSystem.AutoOpenChoiceModDataKey, 0).Should().Be(2);
        chat.Execute("thebasics", player, 0, "charsheetautoopen invalid", response => result = response);
        result!.Status.Should().NotBe(EnumCommandStatus.Success);
        player.GetModData(CharacterSheetSystem.AutoOpenChoiceModDataKey, 0).Should().Be(2);
        chat.Execute("thebasics", player, 0, "charsheetautoopen on", response => result = response);
        result!.Status.Should().Be(EnumCommandStatus.Success);
        player.GetModData(CharacterSheetSystem.AutoOpenChoiceModDataKey, 0).Should().Be(1);
        chat.Execute("thebasics", player, 0, "charsheetautoopen default", response => result = response);
        result!.Status.Should().Be(EnumCommandStatus.Success);
        player.GetModdata(CharacterSheetSystem.AutoOpenChoiceModDataKey).Should().BeNull();
        chat.Get("charsheetautoopen").Should().BeNull();
    }

    [Fact]
    public void GetMissingRequiredFieldLabels_ReturnsMissingRequiredFields()
    {
        var player = CreatePlayer();
        var config = CreateConfig(
            new CharacterSheetFieldDefinition { Id = "nickname", Label = "Nickname", Optional = false, BindTo = "thebasics.nickname" },
            new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression", Optional = false },
            new CharacterSheetFieldDefinition { Id = "appearance", Label = "Appearance", Optional = true }
        );
        player.SetNickname("Alice");

        var missingFields = CharacterSheetSystem.GetMissingRequiredFieldLabels(player, config);

        missingFields.Should().Equal("First Impression");
    }

    [Fact]
    public void GetMissingRequiredFieldLabels_IgnoresAdminOnlyFields()
    {
        var player = CreatePlayer();
        var config = CreateConfig(
            new CharacterSheetFieldDefinition
            {
                Id = "moderationNote",
                Label = "Moderation Note",
                Optional = false,
                Visibility = CharacterSheetFieldVisibilities.Admin
            }
        );

        var missingFields = CharacterSheetSystem.GetMissingRequiredFieldLabels(player, config);

        missingFields.Should().BeEmpty();
    }

    [Fact]
    public void GetMissingRequiredFieldLabels_WhenRoleplayRequirementDisabled_ReturnsEmpty()
    {
        var player = CreatePlayer();
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression", Optional = false });
        config.CharacterSheetRequireRequiredFieldsForRoleplay = false;

        var missingFields = CharacterSheetSystem.GetMissingRequiredFieldLabels(player, config);

        missingFields.Should().BeEmpty();
    }

    [Fact]
    public void BuildClientView_ForOwnSheet_ReturnsEditableNonAdminFields()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        player.SetModdata("BASIC_CHARACTER_SHEET", SerializerUtil.Serialize(new CharacterSheetData
        {
            Fields = new List<CharacterSheetStoredField>
            {
                new CharacterSheetStoredField { FieldId = "summary", Value = "Quiet and watchful" },
                new CharacterSheetStoredField { FieldId = "adminnote", Value = "hidden" }
            }
        }));
        var system = new CharacterSheetSystem
        {
            Config = CreateConfig(
                new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression", Optional = false },
                new CharacterSheetFieldDefinition { Id = "adminnote", Label = "Admin Note", Visibility = CharacterSheetFieldVisibilities.Admin }
            )
        };

        var view = system.BuildClientView(player, new CharacterSheetOpenRequest { Mode = CharacterSheetOpenRequest.ModeOwn });

        view.Success.Should().BeTrue();
        view.CanEdit.Should().BeTrue();
        view.Fields.Should().ContainSingle();
        view.Fields[0].FieldId.Should().Be("summary");
        view.Fields[0].Value.Should().Be("Quiet and watchful");
        view.Fields[0].CanEdit.Should().BeTrue();
    }

    [Fact]
    public void BuildClientView_WhenCharacterSheetsDisabled_ReturnsDisabledErrorCode()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression" });
        config.EnableCharacterSheets = false;
        var system = CreateSystem(player, config);

        var view = system.BuildClientView(player, new CharacterSheetOpenRequest { Mode = CharacterSheetOpenRequest.ModeOwn });

        view.Success.Should().BeFalse();
        view.IsErrorResponse.Should().BeTrue();
        view.ErrorCode.Should().Be(CharacterSheetViewMessage.ErrorCodeDisabled);
    }

    [Fact]
    public void SaveClientFields_WhenCharacterSheetsDisabled_ReturnsDisabledErrorCode()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression" });
        config.EnableCharacterSheets = false;
        var system = CreateSystem(player, config);

        var view = system.SaveClientFields(player, CreateSaveRequest("summary", "Quiet and watchful"));

        view.Success.Should().BeFalse();
        view.IsErrorResponse.Should().BeTrue();
        view.ErrorCode.Should().Be(CharacterSheetViewMessage.ErrorCodeDisabled);
    }

    [Fact]
    public void BuildClientView_ForViewWithoutTarget_ReturnsError()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var system = CreateSystem(player, CreateConfig(new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression" }));

        var view = system.BuildClientView(player, new CharacterSheetOpenRequest { Mode = CharacterSheetOpenRequest.ModeView });

        view.Success.Should().BeFalse();
        view.IsErrorResponse.Should().BeTrue();
        view.Message.Should().Be("thebasics:charsheet-error-view-target");
    }

    [Fact]
    public void BuildClientView_ForViewTarget_ReturnsReadOnlyTargetFields()
    {
        EnsureLangInitialized();
        var viewer = CreatePlayer("player-1", "Alice");
        var target = CreatePlayer("player-2", "Bob");
        target.SetModdata("BASIC_CHARACTER_SHEET", SerializerUtil.Serialize(new CharacterSheetData
        {
            Fields = new List<CharacterSheetStoredField>
            {
                new CharacterSheetStoredField { FieldId = "summary", Value = "Quiet and watchful" }
            }
        }));
        var system = CreateSystem(viewer, target, CreateConfig(new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression" }));

        var view = system.BuildClientView(viewer, new CharacterSheetOpenRequest { Mode = CharacterSheetOpenRequest.ModeView, TargetPlayerUid = target.PlayerUID });

        view.Success.Should().BeTrue();
        view.CanEdit.Should().BeFalse();
        view.TargetPlayerUid.Should().Be(target.PlayerUID);
        view.Fields.Should().ContainSingle(field => field.FieldId == "summary" && field.Value == "Quiet and watchful" && !field.CanEdit);
    }

    [Fact]
    public void SaveClientFields_ForOwnSheet_StoresSubmittedFieldAndReturnsEditableView()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var system = CreateSystem(player, CreateConfig(new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression" }));

        var view = system.SaveClientFields(player, CreateSaveRequest("summary", "Quiet and watchful"));

        view.Success.Should().BeTrue();
        view.IsSaveResponse.Should().BeTrue();
        view.CanEdit.Should().BeTrue();
        view.Fields.Should().ContainSingle(field => field.FieldId == "summary" && field.Value == "Quiet and watchful");
        GetStoredSheetData(player).Fields.Should().ContainSingle(field => field.FieldId == "summary" && field.Value == "Quiet and watchful");
    }

    [Fact]
    public void BuildClientView_ForOptionField_ReturnsOptionChoices()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var system = CreateSystem(player, CreateConfig(new CharacterSheetFieldDefinition
        {
            Id = "demeanor",
            Label = "Demeanor",
            Type = CharacterSheetFieldTypes.Option,
            Options = ["Calm", "Guarded", "Hostile"]
        }));

        var view = system.BuildClientView(player, new CharacterSheetOpenRequest { Mode = CharacterSheetOpenRequest.ModeOwn });

        view.Success.Should().BeTrue();
        view.Fields.Should().ContainSingle();
        view.Fields[0].Type.Should().Be(CharacterSheetFieldTypes.Option);
        view.Fields[0].Options.Should().Equal("Calm", "Guarded", "Hostile");
        view.Fields[0].CanEdit.Should().BeTrue();
    }

    [Fact]
    public void BuildClientView_ForLongStringField_ReturnsEditorRows()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var system = CreateSystem(player, CreateConfig(new CharacterSheetFieldDefinition
        {
            Id = "background",
            Label = "Background",
            Type = CharacterSheetFieldTypes.LongString,
            EditorRows = 8
        }));

        var view = system.BuildClientView(player, new CharacterSheetOpenRequest { Mode = CharacterSheetOpenRequest.ModeOwn });

        view.Success.Should().BeTrue();
        view.Fields.Should().ContainSingle();
        view.Fields[0].EditorRows.Should().Be(8);
    }

    [Fact]
    public void NameTransformer_ForRoleplayName_UsesFullNameWhenNicknameIsMissing()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "fullName", Label = "Full Name" });
        var system = CreateSystem(player, config);
        system.SaveClientFields(player, CreateSaveRequest("fullName", "Dame Alice"));
        var transformer = new NameTransformer(new RPProximityChatSystem { Config = config });

        var formattedName = transformer.GetFormattedName(player, isIC: true, config);

        formattedName.Should().Be("Dame Alice");
    }

    [Fact]
    public void NameTransformer_ForRoleplayName_UsesSheetBackedNicknameBeforeFullName()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(
            new CharacterSheetFieldDefinition { Id = "fullName", Label = "Full Name", BindTo = "thebasics.fullName" },
            new CharacterSheetFieldDefinition { Id = "nickname", Label = "Nickname", BindTo = "thebasics.nickname" }
        );
        var system = CreateSystem(player, config);
        system.SaveClientFields(player, CreateSaveRequest("fullName", "Dame Alice"));
        system.SaveClientFields(player, CreateSaveRequest("nickname", "Ally"));
        var transformer = new NameTransformer(new RPProximityChatSystem { Config = config });

        var formattedName = transformer.GetFormattedName(player, isIC: true, config);

        formattedName.Should().Be("Ally");
        GetStoredSheetData(player).Fields.Should().Contain(field => field.FieldId == "nickname" && field.Value == "Ally");
    }

    [Fact]
    public void NameTransformer_ForRoleplayName_FallsBackToLegacyNickname()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "nickname", Label = "Nickname", BindTo = "thebasics.nickname" });
        player.SetNickname("Legacy Ally");
        var transformer = new NameTransformer(new RPProximityChatSystem { Config = config });

        var formattedName = transformer.GetFormattedName(player, isIC: true, config);

        formattedName.Should().Be("Legacy Ally");
    }

    [Fact]
    public void SetNickname_WithCharacterSheetsEnabled_StoresNicknameInSheetAndClearsLegacyValue()
    {
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "nickname", Label = "Nickname", BindTo = "thebasics.nickname" });
        player.SetNickname("Legacy Ally");

        player.SetNickname("Sheet Ally", config);

        player.GetNickname(config).Should().Be("Sheet Ally");
        player.GetNickname().Should().Be("Alice");
        GetStoredSheetData(player).Fields.Should().ContainSingle(field => field.FieldId == "nickname" && field.Value == "Sheet Ally");
    }

    [Fact]
    public void NameTransformer_ForRoleplayName_UsesConfiguredFullNameBinding()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "legalName", Label = "Legal Name", BindTo = "thebasics.fullName" });
        var system = CreateSystem(player, config);
        system.SaveClientFields(player, CreateSaveRequest("legalName", "Dame Alice"));
        var transformer = new NameTransformer(new RPProximityChatSystem { Config = config });

        var formattedName = transformer.GetFormattedName(player, isIC: true, config);

        formattedName.Should().Be("Dame Alice");
    }

    [Fact]
    public void BuildNametagDisplayName_UsesFullNameWhenNicknameIsMissing()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "fullName", Label = "Full Name" });
        var system = CreateSystem(player, config);
        system.SaveClientFields(player, CreateSaveRequest("fullName", "Dame Alice"));

        var displayName = CharacterSheetSystem.BuildNametagDisplayName(player, new ModConfig
        {
            ShowNicknameInNametag = true,
            ShowPlayerNameInNametag = true
        });

        displayName.Should().Be("Dame Alice (Alice)");
    }

    [Fact]
    public void BuildNametagDisplayName_UsesConfiguredFullNameBinding()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "legalName", Label = "Legal Name", BindTo = "thebasics.fullName" });
        var system = CreateSystem(player, config);
        system.SaveClientFields(player, CreateSaveRequest("legalName", "Dame Alice"));
        config.ShowNicknameInNametag = true;
        config.ShowPlayerNameInNametag = true;

        var displayName = CharacterSheetSystem.BuildNametagDisplayName(player, config);

        displayName.Should().Be("Dame Alice (Alice)");
    }

    [Fact]
    public void BuildNametagDisplayName_DoesNotDuplicatePlayerNameWhenNoNicknameOrFullNameExists()
    {
        var player = CreatePlayer("player-1", "Alice");

        var displayName = CharacterSheetSystem.BuildNametagDisplayName(player, new ModConfig
        {
            ShowNicknameInNametag = true,
            ShowPlayerNameInNametag = true
        });

        displayName.Should().Be("Alice");
    }

    [Fact]
    public void SaveClientFields_ForAdminSheet_WithPrivilege_StoresTargetField()
    {
        EnsureLangInitialized();
        var admin = CreatePlayer("admin-1", "Admin");
        var target = CreatePlayer("player-1", "Alice");
        admin.PrivilegeCheck = privilege => privilege == "commandplayer";
        var system = CreateSystem(admin, target, CreateConfig(new CharacterSheetFieldDefinition { Id = "adminnote", Label = "Admin Note", Visibility = CharacterSheetFieldVisibilities.Admin }));

        var view = system.SaveClientFields(admin, CreateSaveRequest("adminnote", "Needs review", target.PlayerUID, isAdminAction: true));

        view.Success.Should().BeTrue();
        view.IsAdminView.Should().BeTrue();
        view.Fields.Should().ContainSingle(field => field.FieldId == "adminnote" && field.Value == "Needs review" && field.CanEdit);
        GetStoredSheetData(target).Fields.Should().ContainSingle(field => field.FieldId == "adminnote" && field.Value == "Needs review");
    }

    [Fact]
    public void SaveClientFields_ForAdminSheet_WithoutPrivilege_ReturnsError()
    {
        EnsureLangInitialized();
        var editor = CreatePlayer("editor-1", "Editor");
        var target = CreatePlayer("player-1", "Alice");
        var system = CreateSystem(editor, target, CreateConfig(new CharacterSheetFieldDefinition { Id = "adminnote", Label = "Admin Note", Visibility = CharacterSheetFieldVisibilities.Admin }));

        var view = system.SaveClientFields(editor, CreateSaveRequest("adminnote", "Needs review", target.PlayerUID, isAdminAction: true));

        view.Success.Should().BeFalse();
        view.IsErrorResponse.Should().BeTrue();
        GetStoredSheetData(target).Fields.Should().BeEmpty();
    }

    [Fact]
    public void SaveClientFields_ForOwnSheet_RejectsAdminOnlyField()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var system = CreateSystem(player, CreateConfig(new CharacterSheetFieldDefinition { Id = "adminnote", Label = "Admin Note", Visibility = CharacterSheetFieldVisibilities.Admin }));

        var view = system.SaveClientFields(player, CreateSaveRequest("adminnote", "hidden"));

        view.Success.Should().BeFalse();
        view.IsErrorResponse.Should().BeTrue();
        GetStoredSheetData(player).Fields.Should().BeEmpty();
    }

    [Fact]
    public void SaveClientFields_WithInvalidOption_ReturnsError()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var system = CreateSystem(player, CreateConfig(new CharacterSheetFieldDefinition
        {
            Id = "demeanor",
            Label = "Demeanor",
            Type = CharacterSheetFieldTypes.Option,
            Options = ["Calm", "Guarded"]
        }));

        var view = system.SaveClientFields(player, CreateSaveRequest("demeanor", "Hostile"));

        view.Success.Should().BeFalse();
        view.IsErrorResponse.Should().BeTrue();
        GetStoredSheetData(player).Fields.Should().BeEmpty();
    }

    [Fact]
    public void SaveClientFields_ForOptionalOption_WithEmptyValue_ClearsStoredValue()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var system = CreateSystem(player, CreateConfig(new CharacterSheetFieldDefinition
        {
            Id = "demeanor",
            Label = "Demeanor",
            Type = CharacterSheetFieldTypes.Option,
            Optional = true,
            Options = ["Calm", "Guarded"]
        }));
        system.SaveClientFields(player, CreateSaveRequest("demeanor", "Calm"));

        var view = system.SaveClientFields(player, CreateSaveRequest("demeanor", ""));

        view.Success.Should().BeTrue();
        GetStoredSheetData(player).Fields.Should().BeEmpty();
    }

    [Fact]
    public void NicknameRequirementTransformer_WhenCharacterSheetRequiredFieldIsMissing_StopsRoleplayMessage()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression", Optional = false });
        var transformer = new NicknameRequirementTransformer(new RPProximityChatSystem { Config = config });
        var context = new MessageContext { SendingPlayer = player };
        context.SetFlag(MessageContext.IS_ROLEPLAY);

        transformer.ShouldTransform(context).Should().BeTrue();
        var transformedContext = transformer.Transform(context);

        transformedContext.State.Should().Be(MessageContextState.STOP);
        player.SentMessages.Should().ContainSingle()
            .Which.Should().Match<(int GroupId, string Message, EnumChatType ChatType, string Data)>(
                sent => sent.Message == "thebasics:charsheet-required-warning" && sent.ChatType == EnumChatType.CommandError);
    }

    [Fact]
    public void NicknameRequirementTransformer_WhenCharacterSheetRequirementDisabled_DoesNotRequireNickname()
    {
        var player = CreatePlayer("player-1", "Alice");
        var config = CreateConfig(new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression", Optional = false });
        config.CharacterSheetRequireRequiredFieldsForRoleplay = false;
        var transformer = new NicknameRequirementTransformer(new RPProximityChatSystem { Config = config });
        var context = new MessageContext { SendingPlayer = player };
        context.SetFlag(MessageContext.IS_ROLEPLAY);

        transformer.ShouldTransform(context).Should().BeFalse();
    }

    [Fact]
    public void SaveClientFields_WithLaterInvalidField_DoesNotPartiallySaveEarlierField()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var system = CreateSystem(player, CreateConfig(
            new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression" },
            new CharacterSheetFieldDefinition
            {
                Id = "demeanor",
                Label = "Demeanor",
                Type = CharacterSheetFieldTypes.Option,
                Options = ["Calm", "Guarded"]
            }
        ));

        var request = CreateSaveRequest("summary", "Quiet and watchful");
        request.Fields.Add(new CharacterSheetFieldValueMessage { FieldId = "demeanor", Value = "Hostile" });

        var view = system.SaveClientFields(player, request);

        view.Success.Should().BeFalse();
        view.IsErrorResponse.Should().BeTrue();
        GetStoredSheetData(player).Fields.Should().BeEmpty();
    }

    [Fact]
    public void SaveClientFields_WithTooLongValue_ReturnsError()
    {
        EnsureLangInitialized();
        var player = CreatePlayer("player-1", "Alice");
        var system = CreateSystem(player, CreateConfig(new CharacterSheetFieldDefinition { Id = "summary", Label = "First Impression", MaxLength = 3 }));

        var view = system.SaveClientFields(player, CreateSaveRequest("summary", "abcd"));

        view.Success.Should().BeFalse();
        view.IsErrorResponse.Should().BeTrue();
        GetStoredSheetData(player).Fields.Should().BeEmpty();
    }

    [Theory]
    [InlineData(CharacterSheetOpenRequest.ModeOwn)]
    [InlineData(CharacterSheetOpenRequest.ModeView)]
    [InlineData(CharacterSheetOpenRequest.ModeLook)]
    [InlineData(CharacterSheetOpenRequest.ModeAdmin)]
    public void SavingTheRevisionReturnedByAnEditableViewUpdatesOnlyItsTarget(string mode)
    {
        EnsureLangInitialized();
        var admin = mode == CharacterSheetOpenRequest.ModeAdmin;
        var editor = CreatePlayer();
        var target = admin ? CreatePlayer("player-2", "Bob") : editor;
        if (admin) editor.PrivilegeCheck = privilege => privilege == "commandplayer";
        var system = CreateSystem(editor, target, CreateConfig(
            new CharacterSheetFieldDefinition { Id = "summary", Label = "Summary" },
            new CharacterSheetFieldDefinition { Id = "note", Label = "Note", Visibility = CharacterSheetFieldVisibilities.Admin }));
        var open = new CharacterSheetOpenRequest { Mode = mode, TargetPlayerUid = target.PlayerUID };
        var view = system.BuildClientView(editor, open);
        view.CanEdit.Should().BeTrue();
        view.Revision.Should().NotBeNullOrWhiteSpace();
        var fieldId = admin ? "note" : "summary";
        var save = CreateSaveRequest(fieldId, "recovered", view.TargetPlayerUid, view.IsAdminView);
        save.ExpectedRevision = view.Revision;

        var result = system.SaveClientFields(editor, save);

        result.Success.Should().BeTrue();
        result.Revision.Should().NotBe(view.Revision);
        result.Revision.Should().Be(system.BuildClientView(editor, open).Revision);
        GetStoredSheetData(target).Fields.Should().ContainSingle(field => field.FieldId == fieldId && field.Value == "recovered");
        if (admin) GetStoredSheetData(editor).Fields.Should().BeEmpty();
    }

    [Fact]
    public void RevisionsIgnorePresentationButProtectFieldConstraints()
    {
        EnsureLangInitialized();
        var player = CreatePlayer();
        var field = new CharacterSheetFieldDefinition { Id = "summary", Label = "Summary", MaxLength = 60 };
        var system = CreateSystem(player, CreateConfig(field));
        var open = new CharacterSheetOpenRequest();
        var before = system.BuildClientView(player, open);
        field.Label = "First impression";
        field.LayoutSection = CharacterSheetLayoutSections.HeaderSide;
        var moved = system.BuildClientView(player, open);
        moved.Fields[0].Label.Should().Be(field.Label);
        moved.Fields[0].LayoutSection.Should().NotBe(before.Fields[0].LayoutSection);
        moved.Revision.Should().Be(before.Revision);

        field.MaxLength = 20;
        system.BuildClientView(player, open).Revision.Should().NotBe(before.Revision);
    }

    [Fact]
    public void RecoveredSaveCannotReplaceANewerServerAnswer()
    {
        EnsureLangInitialized();
        var player = CreatePlayer();
        var system = CreateSystem(player, CreateConfig(new CharacterSheetFieldDefinition { Id = "summary", Label = "Summary" }));
        var original = system.BuildClientView(player, new CharacterSheetOpenRequest());
        var request = CreateSaveRequest("summary", "draft");
        request.ExpectedRevision = original.Revision;
        system.SaveClientFields(player, CreateSaveRequest("summary", "newer")).Success.Should().BeTrue();
        var rejection = system.SaveClientFields(player, request);
        rejection.Success.Should().BeFalse();
        rejection.ErrorCode.Should().Be(CharacterSheetViewMessage.ErrorCodeStale);
        system.BuildClientView(player, new CharacterSheetOpenRequest()).Fields[0].Value.Should().Be("newer");
    }

    [Theory]
    [InlineData("", "thebasics.nickname")]
    [InlineData("thebasics.nickname", "")]
    [InlineData("", "thebasics.fullName")]
    public void A_rebound_field_cannot_restore_or_write_a_draft_for_the_previous_destination(string before, string after)
    {
        EnsureLangInitialized();
        var player = CreatePlayer();
        var field = new CharacterSheetFieldDefinition { Id = "text", Label = "Text", BindTo = before, MaxLength = 24 };
        var system = CreateSystem(player, CreateConfig(field));
        var open = new CharacterSheetOpenRequest();
        var original = system.BuildClientView(player, open);
        var save = CreateSaveRequest("text", "OldText");
        save.ExpectedRevision = original.Revision;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            SheetDraft Open(CharacterSheetViewMessage v) => new(directory.FullName, "server", player.PlayerUID, v);
            var draft = Open(original);
            draft.Stage(["OldText"]);
            draft.Flush();
            field.BindTo = after;
            var current = system.BuildClientView(player, open);
            current.Fields[0].Value.Should().Be(original.Fields[0].Value);
            current.Fields[0].MaxLength.Should().Be(original.Fields[0].MaxLength);

            current.Revision.Should().NotBe(original.Revision);
            var recovery = Open(current);
            recovery.CanRestore.Should().BeFalse();
            recovery.CopyText().Should().Be("text: OldText");
            system.SaveClientFields(player, save).ErrorCode.Should().Be(CharacterSheetViewMessage.ErrorCodeStale);
            system.BuildClientView(player, open).Fields[0].Value.Should().BeEmpty();
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_display_label_cannot_redirect_an_editor_save_to_a_different_binding(bool concurrent)
    {
        EnsureLangInitialized();
        var player = CreatePlayer();
        var nickname = new CharacterSheetFieldDefinition { Id = "nickname", Label = "Name", BindTo = "thebasics.nickname" };
        var system = CreateSystem(player, CreateConfig(nickname,
            new CharacterSheetFieldDefinition { Id = "story", Label = "Background" }));
        var open = new CharacterSheetOpenRequest();
        var original = system.BuildClientView(player, open);
        var save = CreateSaveRequest("story", "MyStory");
        save.Fields.Insert(0, new() { FieldId = "nickname", Value = "", Unchanged = true });
        save.ExpectedRevision = original.Revision;
        nickname.Label = "Story";
        if (concurrent) system.SaveClientFields(player, CreateSaveRequest("nickname", "Pip")).Success.Should().BeTrue();

        var result = system.SaveClientFields(player, save);

        result.Success.Should().BeTrue();
        result.Fields[0].Value.Should().Be(concurrent ? "Pip" : "");
        result.Fields[1].Value.Should().Be("MyStory");
    }

    [Fact]
    public void A_binding_case_change_does_not_invalidate_the_revision()
    {
        EnsureLangInitialized();
        var player = CreatePlayer();
        var field = new CharacterSheetFieldDefinition { Id = "text", BindTo = "thebasics.nickname", MaxLength = 24 };
        var system = CreateSystem(player, CreateConfig(field));
        var open = new CharacterSheetOpenRequest();
        var before = system.BuildClientView(player, open);
        field.BindTo = "TheBasics.NickName";
        system.BuildClientView(player, open).Revision.Should().Be(before.Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Saving_a_bio_leaves_an_independent_nickname_change_alone(bool admin)
    {
        EnsureLangInitialized();
        var editor = CreatePlayer();
        var target = admin ? CreatePlayer("other", "Doug") : editor;
        if (admin) editor.PrivilegeCheck = p => p == "commandplayer";
        var config = CreateConfig(
            new CharacterSheetFieldDefinition { Id = "summary", Label = "Bio" },
            new CharacterSheetFieldDefinition { Id = "nickname", Label = "Nickname", BindTo = "thebasics.nickname" });
        var system = CreateSystem(editor, target, config);
        var view = system.BuildClientView(editor, new CharacterSheetOpenRequest
        {
            Mode = admin ? CharacterSheetOpenRequest.ModeAdmin : CharacterSheetOpenRequest.ModeOwn,
            TargetPlayerUid = target.PlayerUID
        });
        var save = CreateSaveRequest("summary", "my story", target.PlayerUID, admin);
        save.ExpectedRevision = view.Revision;
        save.Fields.Add(new() { FieldId = "nickname", Value = view.Fields[1].Value, Unchanged = true });
        system.SaveClientFields(target, CreateSaveRequest("nickname", "Bobby")).Success.Should().BeTrue();

        var result = system.SaveClientFields(editor, SerializerUtil.Deserialize<CharacterSheetSaveRequest>(SerializerUtil.Serialize(save)));

        result.Success.Should().BeTrue();
        result.Fields[0].Value.Should().Be("my story");
        result.Fields[1].Value.Should().Be("Bobby");
        GetStoredSheetData(target).Fields.Should().Contain(f => f.FieldId == "nickname" && f.Value == "Bobby");
    }

    [Theory]
    [InlineData("same-field")]
    [InlineData("constraint")]
    [InlineData("binding")]
    [InlineData("wrong-id")]
    [InlineData("old-client")]
    [InlineData("wrong-original")]
    [InlineData("incomplete")]
    [InlineData("other-scope")]
    public void A_partial_save_still_checks_the_sheet_and_all_edited_answers(string reason)
    {
        EnsureLangInitialized();
        var player = CreatePlayer();
        var note = new CharacterSheetFieldDefinition { Id = "note", Label = "Note", MaxLength = 80 };
        var system = CreateSystem(player, CreateConfig(new CharacterSheetFieldDefinition { Id = "bio", Label = "Bio" }, note));
        var view = system.BuildClientView(player, new CharacterSheetOpenRequest());
        var save = CreateSaveRequest("bio", "player");
        save.ExpectedRevision = view.Revision;
        save.Fields.Add(new() { FieldId = "note", Value = view.Fields[1].Value, Unchanged = true });
        system.SaveClientFields(player, CreateSaveRequest("note", "new note")).Success.Should().BeTrue();
        switch (reason)
        {
            case "same-field": system.SaveClientFields(player, CreateSaveRequest("bio", "new bio")).Success.Should().BeTrue(); break;
            case "constraint": note.MaxLength = 55; break;
            case "binding": note.BindTo = "thebasics.fullName"; break;
            case "wrong-id": save.Fields[1].FieldId = "bio"; break;
            case "old-client": save.Fields[1].Unchanged = false; break;
            case "wrong-original": save.Fields[1].Value = "other note"; break;
            case "incomplete": save.Fields.RemoveAt(0); break;
            case "other-scope": save.ExpectedRevision = "another revision"; break;
        }
        var response = system.SaveClientFields(player, save);
        response.ErrorCode.Should().Be(CharacterSheetViewMessage.ErrorCodeStale);
        var current = system.BuildClientView(player, new CharacterSheetOpenRequest());
        current.Fields[0].Value.Should().Be(reason == "same-field" ? "new bio" : "");
        current.Fields[1].Value.Should().Be("new note");
    }

    private static ModConfig CreateConfig(params CharacterSheetFieldDefinition[] fields)
    {
        return new ModConfig
        {
            EnableCharacterSheets = true,
            CharacterSheetRequireRequiredFieldsForRoleplay = true,
            CharacterSheetFields = new List<CharacterSheetFieldDefinition>(fields)
        };
    }

    private static FakeServerPlayer CreatePlayer(string uid = "player-1", string name = "Alice")
    {
        return new FakeServerPlayer(uid, name);
    }

    private static CharacterSheetSystem CreateSystem(IServerPlayer player, ModConfig config)
    {
        return CreateSystem(player, player, config);
    }

    private static CharacterSheetSystem CreateSystem(IServerPlayer editor, IServerPlayer target, ModConfig config)
    {
        return new CharacterSheetSystem
        {
            API = CreateApi(editor, target),
            Config = config
        };
    }

    private static ICoreServerAPI CreateApi(params IServerPlayer[] players)
    {
        var api = Substitute.For<ICoreServerAPI>();
        var server = Substitute.For<IServerAPI>();
        var playerData = Substitute.For<IPlayerDataManager>();
        server.Players.Returns(players);
        api.Server.Returns(server);
        api.PlayerData.Returns(playerData);
        playerData.PlayerDataByUid.Returns(new Dictionary<string, IServerPlayerData>());
        api.Logger.Returns(Substitute.For<ILogger>());
        return api;
    }

    private static CharacterSheetSaveRequest CreateSaveRequest(string fieldId, string value, string targetPlayerUid = "", bool isAdminAction = false)
    {
        var request = new CharacterSheetSaveRequest
        {
            TargetPlayerUid = targetPlayerUid,
            IsAdminAction = isAdminAction
        };
        request.Fields.Add(new CharacterSheetFieldValueMessage { FieldId = fieldId, Value = value });
        return request;
    }

    private static CharacterSheetData GetStoredSheetData(IServerPlayer player)
    {
        return SerializerUtil.Deserialize(player.GetModdata("BASIC_CHARACTER_SHEET"), new CharacterSheetData()) ?? new CharacterSheetData();
    }

    private static void EnsureLangInitialized()
    {
        LangTestHelper.EnsureEnglish();
    }
}
