# TIA Openness MCP —— 工具完整目录（约 265 个 `tia_*`）

> 参数标注：无标注=必填，`?`=可选。以服务端实时 `tools/list` 与 `TiaOpennessMcp/Tools.cs` 分发表为准；本表用于速查与分类导航。
> 依据《TIA Portal Openness》手册实现。

## 项目 / 会话
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_open_project` | `projectPath` | 打开 `.ap1x` 项目 |
| `tia_open_project_readonly` | `projectPath` | 只读打开（分析用） |
| `tia_get_project_readonly` | — | 查询是否只读 |
| `tia_create_project` | `directory`, `projectName` | 新建空项目 |
| `tia_attach` | — | 连接正在运行的博途实例 |
| `tia_save` | — | 保存项目 |
| `tia_close` | — | 关闭并断开 |
| `tia_get_project_info` | — | 项目基本信息 |
| `tia_get_project_metadata` | — | 项目元数据 |
| `tia_get_tia_portal_version` | — | 博途版本 |
| `tia_get_checksum` | — | 项目校验和 |
| `tia_list_languages` | — | 项目语言列表 |
| `tia_archive_project` | `targetDir?`, `archiveName?`, `mode?` | 归档为 `.zap1x` |
| `tia_retrieve_project` | `archivedFile`, `targetDir?` | 从归档检索 |
| `tia_begin_exclusive_access` / `tia_end_exclusive_access` | — | 独占访问（批量提速） |
| `tia_begin_transaction` / `tia_commit_transaction` / `tia_rollback_transaction` | — | 事务 |
| `tia_list_portal_events` | — | Portal 事件 |
| `tia_get_portal_diagnostics` | — | Portal 诊断 |

## 设备 / 硬件
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_list_devices` / `tia_refresh_devices` | — | 列出/刷新设备 |
| `tia_add_plc` | `mlfb`, `name` | 添加 PLC CPU（订货号/固件） |
| `tia_add_device` | `typeIdentifier`, `name` | 添加通用设备 |
| `tia_delete_device` | `name` | 删除设备 |
| `tia_select_plc` | `deviceName` | 选中后续操作目标 PLC |
| `tia_search_hardware` | `filter?` | 搜硬件目录（取 TypeIdentifier/订货号） |
| `tia_plug_module` | `deviceName`, `typeIdentifier`, `moduleName`, `positionNumber?` | 插入模块 |
| `tia_unplug_module` | `deviceName`, `slotNumber` | 拔出模块 |
| `tia_move_device_item` / `tia_copy_device_item` | `deviceName`, `fromSlot`, `toSlot` | 移动/复制机架项 |
| `tia_list_hardware_config` | — | 硬件配置详情 |
| `tia_get_device_item_addresses` | `deviceName?` | 设备项地址 |
| `tia_list_module_channels` | `deviceName?` | 模块通道 |
| `tia_set_hardware_parameter` | `deviceName`, `paramName`, `paramValue` | 设单个硬件参数 |
| `tia_set_hardware_parameters` | `deviceName`, `propValues?` | 批量硬件参数 |
| `tia_update_module_description` | `deviceName?` | 更新模块描述 |

## 网络 / 子网 / PROFINET
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_create_subnet` | `name`, `typeIdentifier?` | 创建子网 |
| `tia_delete_subnet` | `subnetName` | 删除子网 |
| `tia_list_subnets` | — | 列出子网 |
| `tia_set_interface_mode` | `deviceName`, `mode?` | 接口模式(IoController/IoDevice) |
| `tia_connect_interface_subnet` | `deviceName`, `subnetName` | 接口连子网 |
| `tia_list_network_connections` | — | 网络连接 |
| `tia_list_io_systems` | — | IO 系统 |
| `tia_list_port_interconnections` | — | 端口互连 |
| `tia_set_port_interconnection_property` | `deviceName`, `portName`, `propertyName`, `value` | 端口互连属性 |
| `tia_set_profinet_device_name` | `deviceName`, `profinetName` | PROFINET 设备名 |
| `tia_get_profinet_domain_settings` | — | PROFINET 域设置 |
| `tia_get_online_connection_parameters` | — | 在线连接参数 |

## PLC 变量表 / 变量 / 常量
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_create_tag_table` | `tableName` | 建变量表 |
| `tia_delete_tag_table` | `tableName` | 删变量表 |
| `tia_list_tag_tables` | — | 列变量表 |
| `tia_create_tag` | `tableName`, `tagName`, `dataType`, `address?`, `defaultValue?`, `comment?` | 建变量 |
| `tia_list_tags` | `tableName` | 列变量 |
| `tia_delete_tag` | `tableName`, `tagName` | 删变量 |
| `tia_create_tag_group` | `tableName`, `groupName` | 建变量组 |
| `tia_create_plc_constant` | `tableName`, `constantName`, `dataType`, `value`, `comment?` | 建用户常量 |
| `tia_list_constants` | `tableName` | 列常量 |
| `tia_delete_constant` | `tableName`, `constantName` | 删常量 |
| `tia_export_tag_table` | `tableName`, `targetDir?` | 导出变量表 |
| `tia_import_tag_table` | `filePath` | 导入变量表 |

## 程序块（DB/FB/FC/OB/LAD/UDT）
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_create_data_block` | `name`, `number?`, `optimized?`(默认true), `members[]` | 建全局 DB |
| `tia_create_function_block` | `name`, `number?`, `sclSource`, `title?`, `comment?`, `author?` | 建 FB(SCL) |
| `tia_create_function` | 同上 | 建 FC(SCL) |
| `tia_create_organization_block` | 同上 | 建 OB(SCL) |
| `tia_create_lad_block` | (见 schema) | 建 LAD 梯形图块 |
| `tia_create_udt` | `name`, `sclSource` | 建 UDT(SCL TYPE) |
| `tia_list_udts` / `tia_get_udt`(`name`) / `tia_delete_udt`(`name`) | | UDT 列/查/删 |
| `tia_export_udt`(`udtName`,`targetDir?`) / `tia_import_udt`(`filePath`) | | UDT 导出/导入 |
| `tia_list_blocks` | — | 列所有块 |
| `tia_delete_block` | `name` | 删块 |
| `tia_get_block_attributes` | `name` | 块属性/元数据 |
| `tia_set_block_comment` | `blockName`, `cultureName?`, `comment` | 多语言块注释 |
| `tia_open_block_editor` | `blockName` | 打开块编辑器 |
| `tia_protect_block` / `tia_unprotect_block` | `name`, `password` | 块保护/解保护 |
| `tia_set_block_download_password` | `password`, `deviceName?` | 块下载绑定密码 |
| `tia_set_ob_priority` | `blockName`, `priority` | OB 优先级 |
| `tia_create_block_group` / `tia_delete_block_group`(`name`) / `tia_list_block_groups` | | 块组 |
| `tia_create_prodiag_fb` | `blockName`, `fbNumber` | 建 ProDiag FB |
| `tia_set_prodiag_property`(`blockName`,`propValues`) / `tia_list_prodiag_supervisions`(`blockName`) | | ProDiag |

## 导入 / 导出
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_import_block_xml` | `xml` | 导入 SimaticML XML 块 |
| `tia_import_block_from_file` | `filePath` | 从文件导入块 |
| `tia_export_block` | `name` | 导出块（返回 XML） |
| `tia_export_block_to_file` | `name`, `targetDir?` | 导出块到文件 |
| `tia_export_all_blocks` | `targetDir?` | 批量导出所有块 |
| `tia_export_simatic_ml` | `blockName`, `targetDir?` | 导出 SimaticML 文档信息 |
| `tia_import_external_source` / `tia_delete_external_source`(`sourceName`) / `tia_list_external_sources` | | 外部源 |
| `tia_export_cax` | `scope?`, `exportPath?`, `deviceName?`, `logPath?` | CAx/AML 导出 |
| `tia_import_cax` | `filePath`, `importOption?`, `logPath?` | CAx/AML 导入 |

## 编译 / 下载 / 在线
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_compile` | `target?` | 编译软件或指定块 |
| `tia_download` | `deviceName?`, `options?`, `stopBefore?`, `startAfter?`, `interfaceMode?`, `pcInterfaceName?` | 下载到 PLC |
| `tia_download_with_master_password` | `password` | 带主密码下载 |
| `tia_download_to_folder` | `targetDir?` | 下载到 Windows 文件夹 |
| `tia_upload` | `ipAddress`, `interfaceMode?`, `pcInterfaceName?` | 上传站到项目 |
| `tia_online_state` | `deviceName?` | 在线状态 |
| `tia_plc_run` / `tia_plc_stop` | `deviceName?` | RUN/STOP |
| `tia_compare_online` | — | 离线↔在线比较 |
| `tia_cross_references` | `filter?`, `scope?` | 交叉引用 |
| `tia_get_plc_access_level` | — | PLC 访问级别 |
| `tia_assign_pc_interface` | `interfaceName?` | 指定 PG/PC 接口 |
| `tia_update_plc_program` | — | 更新 PLC 程序 |

## 监视表 / 强制表
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_create_watch_table` / `tia_delete_watch_table` | `tableName` | 监视表建/删 |
| `tia_add_watch_entry` | `tableName`, `address`, `dataType?`, `displayFormat?` | 加监视项 |
| `tia_list_watch_force_tables` | `deviceName?` | 列监视/强制表 |
| `tia_create_force_table` | `tableName` | 建强制表 |
| `tia_force_variable` | `tableName`, `address`, `dataType?`, `value` | 强制变量 ⚠️影响真实设备 |
| `tia_unforce_variable` | `tableName`, `address` | 取消强制 |

## HMI（经典 + Unified）
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_list_hmi_screens` | `deviceName?` | 列画面 |
| `tia_create_hmi_screen` | `deviceName?`, `screenName`, `folderName?` | 建画面 |
| `tia_export_hmi_screen` | `name`, `targetDir?` | 导出画面 |
| `tia_import_hmi_screen` | `filePath`, `deviceName?` | 导入画面 |
| `tia_create_hmi_folder` | `deviceName?`, `folderName`, `parentFolderName?` | 建画面文件夹 |
| `tia_list_hmi_tags` | `deviceName?` | 列 HMI 变量 |
| `tia_create_hmi_tag` | `deviceName?`, `tableName`, `tagName`, `dataType?`, `comment?` | 建 HMI 变量 |
| `tia_delete_hmi_tag` | `deviceName?`, `tableName`, `tagName` | 删 HMI 变量 |
| `tia_create_hmi_tag_group` | `deviceName?`, `tableName`, `groupName` | HMI 变量组 |
| `tia_import_hmi_tags_from_plc` | `hmiDeviceName?`, `plcDeviceName?`, `tableName`, `nameFilter?` | 从 PLC 导入 |
| `tia_list_plc_controller_tags` | `hmiDeviceName?`, `plcDeviceName?` | PLC 控制器变量 |
| `tia_add_hmi_control` | `deviceName?`, `screenName`, `controlType`, `controlName?` | 加画面控件 |
| `tia_set_hmi_control_property` | `deviceName?`, `screenName`, `controlName`, `propName`, `value` | 设控件属性 |
| `tia_delete_hmi_control` | `deviceName?`, `screenName`, `controlName` | 删控件 |
| `tia_list_hmi_textlists` / `tia_list_hmi_connections` / `tia_list_hmi_graphic_lists` / `tia_list_hmi_cycles` | `deviceName?` | 各类列表 |
| `tia_list_hmi_vb_scripts` | `deviceName?` | 列 VB 脚本 |
| `tia_create_hmi_vb_script` | `deviceName?`, `scriptName`, `sourceCode?` | 建 VB 脚本 |
| `tia_update_hmi_vb_script` | `deviceName?`, `scriptName`, `sourceCode` | 改 VB 脚本 |
| `tia_export_hmi_data` | `deviceName?`, `dataType`, `targetDir?` | 导出 HMI 数据 |
| `tia_import_hmi_data` | `deviceName?`, `dataType`, `filePath` | 导入 HMI 数据 |
| `tia_get_hmi_unified_info` | — | Unified 概览 |
| `tia_list_hmi_unified_alarm_classes` / `data_logs` / `system_variables` / `logging_tags` / `analog_alarms` / `discrete_alarms` | `deviceName?` | Unified 各列表 |
| `tia_get_hmi_unified_plant_model` / `runtime_settings` / `script_dynamization` | `deviceName?` | Unified 详情 |

## 库 / 主副本 / 库类型
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_open_library` | `libraryPath`, `readWrite?` | 打开全局库 |
| `tia_close_library` / `tia_save_library`(`targetDir?`) | | 关闭/保存库 |
| `tia_compare_library` | `otherLibraryPath` | 比较库 |
| `tia_cleanup_library` / `tia_unify_project_library` | — | 清理/统一 |
| `tia_list_master_copies` | — | 列主副本 |
| `tia_create_from_master_copy` | `masterCopyName`, `kind?`, `blockGroupName?` | 由主副本创建 |
| `tia_create_master_copy` | `blockName`, `masterCopyName?` | 生成主副本 |
| `tia_delete_master_copy` | `masterCopyName` | 删主副本 |
| `tia_list_library_types` / `list_library_languages` / `list_library_alarm_textlists` | — | 库类型/语言/报警 |
| `tia_update_library_type` | `typeName` | 更新库类型 |
| `tia_set_library_type_default_version` | `typeName`, `version` | 设默认版本 |

## 工艺对象（Motion Control）
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_list_technology_objects` | — | 列工艺对象 |
| `tia_create_technology_object` | `typeId`, `name`, `version?`, `parameters?` | 建工艺对象 |
| `tia_delete_technology_object` | `name` | 删 |
| `tia_set_technology_parameter` | `name`, `param`, `value` | 设参数 |
| `tia_get_technology_parameter` | `name`, `param` | 读参数 |
| `tia_list_technology_parameters` | `name` | 列参数 |
| `tia_compile_technology_object` | `name` | 编译 |
| `tia_export_technology_object` | `name`, `targetDir?` | 导出 |

## 用户管理（UMAC / UMC）
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_list_umac` | — | 列 UMAC 用户/角色 |
| `tia_create_umac_user` | `userName`, `password`, `comment?`, `active?` | 建用户 |
| `tia_delete_umac_user` | `userName` | 删用户 |
| `tia_set_umac_user_password` | `userName`, `password` | 改密码 |
| `tia_activate_umac_user` | `userName`, `active?` | 启停用户 |
| `tia_create_umac_role` / `tia_delete_umac_role` | `roleName`(+`comment?`) | 角色建/删 |
| `tia_list_umac_functions` | — | 功能权限 |
| `tia_assign_umac_role` | `userName`, `roleName` | 分配角色 |
| `tia_create_umc_user` | `userName`, `password`, `displayName?` | 建 UMC 用户 |
| `tia_create_umc_user_group` | `groupName`, `description?` | 建 UMC 用户组 |
| `tia_get_umc_password_policy` | — | UMC 密码策略 |

## 安全 / OPC UA / 证书 / 防火墙 / TLS / Syslog
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_get_safety_info` | — | 故障安全信息 |
| `tia_set_safety_password`(`newPassword`) / `revoke_safety_password`(`currentPassword`) | | Safety 密码 |
| `tia_login_safety`(`currentPassword`) / `logoff_safety` | | Safety 登录/登出 |
| `tia_print_safety` | `printer?`, `targetPath?`, `documentName?`, `option?` | 打印 Safety |
| `tia_list_failsafe_units` | — | F 单元 |
| `tia_get_ncu_safety_info` | `deviceName?` | SINUMERIK Safety |
| `tia_set_ncu_safety_param` | `deviceName`, `propValues` | 设 NCU Safety |
| `tia_get_opcua_config` | — | OPC UA 配置 |
| `tia_create_opcua_user`(`userName`,`password`) / `delete_opcua_user`(`userName`) | | OPC UA 用户 |
| `tia_set_opcua_interface_enabled` | `interfaceName`, `enabled?` | 启停接口 |
| `tia_delete_opcua_interface` | `interfaceName` | 删接口 |
| `tia_get_opcua_security_info` | — | 安全策略 |
| `tia_export_opcua_xml` | `deviceName?`, `targetPath?` | 导出 OPC UA XML |
| `tia_get_certificate_info` | — | 证书概览 |
| `tia_import_certificate` | `filePath`, `password?`, `deviceName?` | 导入证书 |
| `tia_export_certificate` | `certId`, `targetPath?`, `format?`, `deviceName?` | 导出证书 |
| `tia_delete_certificate` | `certId`, `deviceName?` | 删证书 |
| `tia_list_firewall_rules`(`deviceName?`) / `set_firewall_rule`(`deviceName?`,`ruleName`,`propValues`) | | 防火墙规则 |
| `tia_get_tls_config` / `set_tls_config`(`propValues`) | | TLS |
| `tia_get_syslog_config` / `set_syslog_config`(`propValues`) | | Syslog |

## Web 服务器 / 诊断 / 系统
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_get_web_server_info` | — | Web 服务器信息 |
| `tia_set_web_server_config` | `propValues` | Web 配置 |
| `tia_set_web_server_user` | `userName`, `password`, `permissions?` | Web 用户 |
| `tia_export_system_diagnostics` | `targetPath` | 导出系统诊断 |
| `tia_import_system_diagnostics` | `filePath` | 导入系统诊断 |
| `tia_get_redundancy_info` | — | 冗余信息 |
| `tia_list_system_data_types` | — | 系统数据类型 |
| `tia_list_software_units` / `create_software_unit`(`unitName`) / `delete_software_unit`(`unitName`) | | 软件单元 |
| `tia_get_web_server_info` | — | Web 服务器 |

## 报警文本 / 多语言文本
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_list_plc_alarm_textlists` | — | PLC 报警文本列表 |
| `tia_export_plc_alarm_classes`(`targetDir?`) / `import_plc_alarm_classes`(`filePath`) | | 报警类别 |
| `tia_export_plc_alarm_texts` | `targetPath?`, `mode?`, `languages?` | 报警文本 XLSX 导出 |
| `tia_import_plc_alarm_texts` | `filePath`, `mode?`, `languages?` | 报警文本导入 |
| `tia_list_texts` | `filter?` | 列多语言文本 |
| `tia_set_text` | `blockName`, `attribute?`, `cultureName`, `text` | 写多语言文本 |
| `tia_export_texts`(`targetPath?`,`languages?`) / `import_texts`(`filePath`,`languages?`) | | 文本导出/导入 |

## 驱动（StartDrive）
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_list_drive_objects` | — | 列驱动对象 |
| `tia_get_drive_bico_parameters` / `get_drive_telegram_config` / `get_drive_motor_encoder_config` | `deviceName?` | 驱动读取 |
| `tia_set_drive_parameter` | `deviceName`, `propValues` | 设驱动参数 |
| `tia_set_drive_telegram` | `deviceName`, `telegramType` | 设报文 |

## 样式指南 / 应用测试 / SiVArc
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_get_styleguide_info` | — | 样式指南信息 |
| `tia_run_styleguide` | `ruleSetName?` | 运行样式检查 |
| `tia_export_styleguide_rules` | `targetPath?` | 导出规则 |
| `tia_get_test_info` | — | 应用测试信息 |
| `tia_run_test` | `testCaseName` | 运行测试用例 |
| `tia_export_test_results` | `targetPath?` | 导出测试结果 |
| `tia_get_sivarc_info` | — | SiVArc 信息 |
| `tia_create_sivarc_rule_group` | `groupName` | 建规则组 |
| `tia_create_sivarc_rule` | `groupName`, `ruleName`, `ruleExpression?` | 建规则 |
| `tia_generate_sivarc_screens` | — | 生成画面 |

## 团队协作（Teamcenter / VCI / Multiuser）
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_get_teamcenter_info` / `get_teamcenter_connection` | — | Teamcenter 信息/连接探测 |
| `tia_connect_teamcenter` | `serverUrl`, `userName`, `password` | 连接 |
| `tia_disconnect_teamcenter` | — | 断开 |
| `tia_save_to_teamcenter` | `itemId?`, `comment?` | 保存 |
| `tia_checkin_teamcenter`(`comment?`) / `checkout_teamcenter`(`itemId`) | | 签入/签出 |
| `tia_search_teamcenter` | `query` | 搜索 |
| `tia_list_vci_workspaces` / `list_vci_workspace_mappings` / `list_vci_workspace_languages` | — | VCI 工作区 |
| `tia_vci_sync` | `workspaceName?`, `action?` | VCI 同步 |
| `tia_list_multiuser_projects` | — | 多用户项目 |
| `tia_connect_multiuser_server` | `alias?`, `protocol?`, `host`, `port?` | 连服务器 |
| `tia_submit_multiuser` | — | 提交 |
| `tia_get_multiuser_lock_state` | — | 锁状态 |

## 其它
| 工具 | 参数 | 作用 |
|------|------|------|
| `tia_list_ccdx_transfer_areas` | — | CCDX 传输区 |
