# Inventario de migraciones historicas 001-101

Migraciones preservadas integras desde la raiz de `db/migrations/`; no se modifico su contenido. Este inventario registra solo metadatos y hashes SHA-256.

Tratamiento comun: `HISTORICAL_PRESERVED`. No reejecutar en una base creada por el baseline 101. En una base existente, aplicar solo las migraciones necesarias segun su version real y el procedimiento de despliegue vigente. El baseline v2.0 consolida el estado final normalizado al corte 101; no sustituye la trazabilidad historica.

| # | Archivo | Bytes | SHA-256 | Tratamiento |
|---|---|---:|---|---|
| 01_ | 01_2026-10-30_planificacion_vacaciones.sql | 2277 | `f18f2b34a54a63926cfb83ee2e3f74b97be7f8fa7ae0d33b5c5d1253eaccd3c7` | HISTORICAL_PRESERVED |
| 02_ | 02_2026-11-02_empleados_buk_sync.sql | 1076 | `ac17876278f37b62e18bd7e98f41238c3497afbce84f20df300a1c6421707147` | HISTORICAL_PRESERVED |
| 03_ | 03_2026-11-02_integraciones.sql | 4689 | `cd5fdc5cf65d30e44f0087d3d1ca42c7f764dd8cbf2630ce3cc5b21da698d704` | HISTORICAL_PRESERVED |
| 04_ | 04_2026-11-02_integraciones_authtype.sql | 1066 | `147ef30390fcbd308babf006f9fdd62e08d693177d97cfec96300d05f583d7ea` | HISTORICAL_PRESERVED |
| 05_ | 05_2026-11-03_vacaciones_definitions.sql | 2591 | `1dd7ec390a8d464660bc7910ca7ca73cfede80a5990def1ada2a430dac3bc684` | HISTORICAL_PRESERVED |
| 06_ | 06_2026-11-05_appusers_identidad_externa.sql | 2022 | `e88a0054b41c4f5b7d6cb0d19c82c15fe4f6d2fbf3347b7038fef66121b6d0e6` | HISTORICAL_PRESERVED |
| 07_ | 07_2026-11-07_indicadores_snapshot.sql | 8049 | `410805d1c2f676e8ccc049597df8c33aa290b340c8d9c4ae9a68f56cfcab8c7e` | HISTORICAL_PRESERVED |
| 08_ | 08_2026-11-08_backfill_planes_noviembre.sql | 3737 | `04890ef2641dfc17e203041ebe9425c0178696fe2854b4deb88ffa7ca96a1d33` | HISTORICAL_PRESERVED |
| 09_ | 09_2026-11-08_fifo_bolsas_tipo_solicitud.sql | 1595 | `9b2b7ef8d1f0bff6d59ee007eb336cf96b18389d39f9788a5877edcf2c22894f` | HISTORICAL_PRESERVED |
| 10_ | 10_2026-11-11_entra_impersonacion.sql | 1912 | `0b0d219b61c960845863014b835565e96b0e543e1b9ab07dbcef2f694c484b72` | HISTORICAL_PRESERVED |
| 100 | 100_2026-12-14_corte_definitivo_vacaciones.sql | 445766 | `3d633f53b191f3df87e945d9826f290b05351756e98279b56c882f54805a61d0` | HISTORICAL_PRESERVED |
| 101 | 101_2026-12-14_normalizacion_definitiva_fase2.sql | 27750 | `48aaeff91084539c67e8e6c9a39032c53ac2d678b0c1ff0cd14e1f3299c5a4e5` | HISTORICAL_PRESERVED |
| 11_ | 11_2026-11-13_convenios_documentos_buk.sql | 1855 | `a1d451e4ff52a982b2493feadf4891056a7a4051e0517fac1d584216b476a7b4` | HISTORICAL_PRESERVED |
| 12_ | 12_2026-11-13_cron_vacaciones_indicadores.sql | 1666 | `6e84327901e2c3dab7477550b12b8707ebba6f5d31d1912622fb3edd066567ad` | HISTORICAL_PRESERVED |
| 13_ | 13_2026-11-13_empleados_documento_y_convenios.sql | 2452 | `1213c40ba52912663fece1cc4d9bd72ccafcd8207e5dcf3332d0dc95b332a78f` | HISTORICAL_PRESERVED |
| 14_ | 14_2026-11-13_portals_indices.sql | 1883 | `67d373813976f5f3667d2ab41e8977efa6c804f8971ada57ef41bbc19adc8292` | HISTORICAL_PRESERVED |
| 15_ | 15_2026-11-14_vacaciones_consolidar_gemelos_buk.sql | 12317 | `1c3078884f9201dd58f7a8755577c7716b73725e7046f7daba787bd299c3b9b2` | HISTORICAL_PRESERVED |
| 16_ | 16_2026-11-17_base_maestra_validacion.sql | 3663 | `f670f4053c0c646275caa44e3f0e6b995c5777fe18fbca757175c666a5edeab5` | HISTORICAL_PRESERVED |
| 17_ | 17_2026-11-18_base_maestra_inyeccion.sql | 2468 | `4ba212a7f74015ab702195313aeffb7937fa945f20b7ef9b3481cf51ff7f688f` | HISTORICAL_PRESERVED |
| 18_ | 18_2026-11-18_c4_ledger_final_espejo.sql | 3099 | `9f7bf62032b55978cd3800fa4ab1dcbab54d412393fc1014d6412f7acf7cb2a8` | HISTORICAL_PRESERVED |
| 19_ | 19_2026-11-18_reset_4capas_schema.sql | 12360 | `4a52664a45df088a16d4cc243c835f36a0f279be7e1d166dfb3f26b004cfe25c` | HISTORICAL_PRESERVED |
| 20_ | 20_2026-11-19_empleados_indices_busqueda_camaleon.sql | 1894 | `ea6061eb19f0e4d63466aa869e8e8b6332dee5f55e970e8b372fa95fb005e3ad` | HISTORICAL_PRESERVED |
| 21_ | 21_2026-11-19_ledger_final_recalculo_saldo.sql | 2728 | `dcd1e493d058e43df7351954ee83638fdde9adb2ff805fbba446faf8bf4fb143` | HISTORICAL_PRESERVED |
| 22_ | 22_2026-11-20_backfill_planes_bolsas_fifo.sql | 8734 | `3b5a7cbd8791b4e8f1f471098fd67d671cf1fc2284a9bbf662f14cefaa20eaad` | HISTORICAL_PRESERVED |
| 23_ | 23_2026-11-20_planificacion_desglose_bolsas.sql | 1586 | `4d0751e2d861e1c6263e878e4bb16c014b2343029ad04ef00a4526572259ab5a` | HISTORICAL_PRESERVED |
| 24_ | 24_2026-11-22_bloque1_empleados_usuarios.sql | 7312 | `060db74766b64d8e9b644a5ca033c586c3c3d1e279b0b5143841858694f4a031` | HISTORICAL_PRESERVED |
| 25_ | 25_2026-11-22_bloque2_sync.sql | 3351 | `a9aadab7a4c4becf2f08d063829721bf2725dc142bcd548d71aa9c88379544f9` | HISTORICAL_PRESERVED |
| 26_ | 26_2026-11-22_bloque2b_sync.sql | 3051 | `185221a5e154f27490efca8ca042ee7131279e0d4ea46e9adf888e484dc8e011` | HISTORICAL_PRESERVED |
| 27_ | 27_2026-11-22_bloque3a_portals_code.sql | 3534 | `3b4e83525f5677d8ca09dae7a079704e7165c34949c4a68f42f331a712ae2471` | HISTORICAL_PRESERVED |
| 28_ | 28_2026-11-22_bloque3b_log_impersonation.sql | 2013 | `db4064277614b5308eedb90781043a21c8bb4f56251a5c29319f174c20c92150` | HISTORICAL_PRESERVED |
| 29_ | 29_2026-11-22_bloque3c_ttl_suplantacion.sql | 936 | `6b5c0fbd30eeb4b28166e7d026049ad47ca5f130204f3f8e755f49710be4267e` | HISTORICAL_PRESERVED |
| 30_ | 30_2026-11-23_empleado_periodos.sql | 554 | `76494f994ec550a6b9fc8e10369b8f6f6dddde4c9c74c179aabbee00718ce3f1` | HISTORICAL_PRESERVED |
| 31_ | 31_2026-11-23_remuneraciones_importacion_staging.sql | 6165 | `2057c90f84c7148b40df0a39fbf3689f762f4d55fd1b3bfad39af1dcff717cff` | HISTORICAL_PRESERVED |
| 32_ | 32_2026-11-23_solicitudes_estado_mapeo.sql | 3763 | `520be0eb1552da4149a624f2b3c8eb693392536f4f192d3d17ca83d0e87bfd1e` | HISTORICAL_PRESERVED |
| 33_ | 33_2026-11-23_importacion_validaciones_acumuladas.sql | 2470 | `7d299c9d31eedf20b653ce058179b88b2118f9117d3b6c6bfb5276ba3b832d82` | HISTORICAL_PRESERVED |
| 34_ | 34_2026-11-23_ledger_version_vigente.sql | 2172 | `1705f897723b9c1e3bea30d46177e406bfc450f9634e76b899ea5f61345f6568` | HISTORICAL_PRESERVED |
| 35_ | 35_2026-11-23_solicitudes_tipo.sql | 480 | `e5690af7e418847dc975b5cb6473d2ed107caf0c336b13a4a1b6edeafc68c2f9` | HISTORICAL_PRESERVED |
| 36_ | 36_2026-11-23_vacaciones_movimientos.sql | 16835 | `993592fab1475af5410cff6112d31f0c0b4809ac22bc9ef44aa283fb810f2e8c` | HISTORICAL_PRESERVED |
| 37_ | 37_2026-11-23_vacaciones_acumulada_reasignacion.sql | 4022 | `05648302e0c182d1f6c2b60f2ad68f67be93450c5094e5456f46731695dc8d84` | HISTORICAL_PRESERVED |
| 38_ | 38_2026-11-23_saldos_enlaces_modo_borradores.sql | 5707 | `caf41fef2a0eff69a7922f992a2c1d338d405b2b2430402281ea89fcfbc7e8b6` | HISTORICAL_PRESERVED |
| 39_ | 39_2026-11-24_truncas_api_movimientos.sql | 1888 | `8ea9070aa83ff6e783faee9daf9cd45a4907dbfb72e054fd06b404ff975c2b47` | HISTORICAL_PRESERVED |
| 40_ | 40_2026-11-24_drop_tablas_simplificacion.sql | 3448 | `10a4720027f9d065fa5386be7668274d1f0ef22d8d826763c06a7527beff076b` | HISTORICAL_PRESERVED |
| 41_ | 41_2026-11-24_widen_bolsa_acumuladas.sql | 695 | `d15f8302f687f3c07f4021ef806732e12aa57633a10630cb240ed8f3a32ed6d9` | HISTORICAL_PRESERVED |
| 42_ | 42_2026-11-24_movimientos_modelo_v2_constraints.sql | 1820 | `688c46a3e9a432d453e3e2a7e5a8b89630a3cc431b0627e4e71d931fb2f6ab74` | HISTORICAL_PRESERVED |
| 43_ | 43_2026-11-24_limpieza_columnas_solicitudes.sql | 317 | `6588ffdbdf7708d2a70eb2124c104b06f6f90e5afb5b54466abe353e2271edbc` | HISTORICAL_PRESERVED |
| 44_ | 44_2026-11-24_drop_solicitudes_tipo.sql | 153 | `befcb61dbeaf0f9fd137df402354faae702aada9c03e1e394a037da8e18bf1d8` | HISTORICAL_PRESERVED |
| 45_ | 45_2026-11-24_compensadas_bolsa_vencidas.sql | 419 | `f9b7be37afdf05404238903cdeaffe1376dff814fc18e8242423f131bc716f53` | HISTORICAL_PRESERVED |
| 46_ | 46_2026-11-24_revert_compensadas_solo_legales.sql | 365 | `0da876898018fb47b4c92a0649cfa7295c1ffc7653acaca497a5fbb193b6a350` | HISTORICAL_PRESERVED |
| 47_ | 47_2026-11-25_remapeo_staging.sql | 3782 | `7db6d8fe2f2fb644061a790f0e2bcdb92e7ea921428622650d9b140750d64554` | HISTORICAL_PRESERVED |
| 48_ | 48_2026-11-25_estados_mapeo_corte_temp.sql | 356 | `caaaacffba974ee1e6eb589988de0701be368eb71f2615018b9fdfcb6cad5ddf` | HISTORICAL_PRESERVED |
| 49_ | 49_2026-11-25_staging_convenios_ledger.sql | 5090 | `05747857f31322a461ebee1994a6093a4e5a4d4f719a49103b7dd153b9e62004` | HISTORICAL_PRESERVED |
| 50_ | 50_2026-11-25_backfill_maximo_goce.sql | 568 | `42a2fa55c8ce55ac388ae06a069dee7af3494ada8ca9f905f7de67a4c5d04a81` | HISTORICAL_PRESERVED |
| 51_ | 51_2026-11-25_indicador_dimensiones_devengo.sql | 942 | `ab4d6572801acc76ae865b11bdb05f761d7a699cf9a6d4a916d69392bf1f6a68` | HISTORICAL_PRESERVED |
| 52_ | 52_2026-11-25_vacaciones_alertas.sql | 6524 | `a4f4d01ae44b83268aac00340680dbc62b2c97d19178c82ea49026c219ffbdca` | HISTORICAL_PRESERVED |
| 53_ | 53_2026-11-26_empleados_departamento_y_historial.sql | 1384 | `1b6963b5e99c2b053cad9523c1f5408c1cfb6f9602db28e307fdddef933b2aac` | HISTORICAL_PRESERVED |
| 54_ | 54_2026-11-26_fix_employees_history_path.sql | 605 | `4c325ab1efc52c22475e5fdcc20695055789b9fcb95ae3bcbe05f659d2628b65` | HISTORICAL_PRESERVED |
| 55_ | 55_2026-11-27_limpiar_empleados_historicos.sql | 9336 | `f50fa2fd9183b00c1d9f1d7b450bc15717f1081a415254bbb3153a04e1df1f0a` | HISTORICAL_PRESERVED |
| 56_ | 56_2026-11-27_cesados_traslados_portal_externo.sql | 9760 | `7c9131a7a6c0829a19c11f9e2bdbe747188899e9b212cb4c486b1568a25fa41d` | HISTORICAL_PRESERVED |
| 57_ | 57_2026-11-27_cesado_origen_y_desactivacion.sql | 1743 | `81abae139a3c79873670e672750cea5650f39bf2d2860f4f37615a506e43e582` | HISTORICAL_PRESERVED |
| 58_ | 58_2026-11-27_traslado_ultima_consulta_zoho.sql | 816 | `2ab998432acfc4f386ae37c4abdc8c0382a3d848b52cbcfcf0839e92d01cf05e` | HISTORICAL_PRESERVED |
| 59_ | 59_2026-11-27_cesado_permite_duplicados.sql | 931 | `0bd3f5971312a330fa96dabb17ee56a6b39a7da8867bb879cd2079b55b920412` | HISTORICAL_PRESERVED |
| 60_ | 60_2026-11-27_cesado_liquidacion_1_0.sql | 722 | `043bbe6d7a78bdd3ba51ef2f7aad03ca59b4eb6e1e8a83ef9407f1884b84f47d` | HISTORICAL_PRESERVED |
| 61_ | 61_2026-11-27_empleados_boss_map.sql | 1904 | `28b78d6f7762f45323287ac0153d97a8451a12a15d7c3740c25d500545233a02` | HISTORICAL_PRESERVED |
| 62_ | 62_2026-11-27_mpav_planificacion_adaptativa.sql | 5633 | `7c245971d3cb1bc855d06f6204b06de71f73b9112e9be04500072ec386f3910c` | HISTORICAL_PRESERVED |
| 63_ | 63_2026-11-27_planificacion_borrado_logico.sql | 1717 | `b64da545788a09eab116098eee12ac75d79a789683c6a8ddac1d61b69f0cf04e` | HISTORICAL_PRESERVED |
| 64_ | 64_2026-11-27_mpav_h4_rowversion_indice_tdrift.sql | 2443 | `729b9eb35e0fea21d8bbce514f815086795e69000c8a7adeb629731581908ae4` | HISTORICAL_PRESERVED |
| 65_ | 65_2026-11-29_planificacion_connect_id.sql | 2509 | `5df597a5ab8fc8900f96c4b4cd37e3592082bb81a0961902bcc048bc3d931f94` | HISTORICAL_PRESERVED |
| 66_ | 66_2026-11-29_planificacion_conciliacion.sql | 5356 | `e3c45d678e4edac9580731c8a3e55475dc59d232809e420da8d3ed34e1c4f451` | HISTORICAL_PRESERVED |
| 67_ | 67_2026-11-29_planificacion_envios.sql | 5895 | `7417e330b5184c5d1f36fb42d3fbce481693fe670a20ef732b042f56a7f79094` | HISTORICAL_PRESERVED |
| 68_ | 68_2026-11-29_cron_vacaciones_tres_horarios.sql | 1361 | `5b3c5e8d7d92799b7da5a5330c11127afcd8f9e8179c477b5d91e508b7f72807` | HISTORICAL_PRESERVED |
| 69_ | 69_2026-11-30_planificacion_origen.sql | 1858 | `37715fb2e290f6c1566e83b8e0cf98f5fbc0ac7ca0dbada55d880ac21f22264c` | HISTORICAL_PRESERVED |
| 70_ | 70_2026-11-30_cesado_proceso_expediente.sql | 16858 | `a19d6f1ae34dafd93a7f28ec706838cd7cd6d8180ee6bdba396d8dbd4853a848` | HISTORICAL_PRESERVED |
| 71_ | 71_2026-11-30_zoho_kardex.sql | 13439 | `3d86d392fc2023e836c8b3a999f31bfcb53eb7f929800472b7f6578cf44e2e5c` | HISTORICAL_PRESERVED |
| 72_ | 72_2026-11-30_traslado_activos_zoho.sql | 12766 | `0c45a88c2c1609fe16cc6d98545b8f6860140228c94d6dec19debc4b751d9189` | HISTORICAL_PRESERVED |
| 73_ | 73_2026-11-30_cesado_proceso_activos_historial.sql | 8938 | `8554124c4491ab71e1f711c6bbcec36d7677a88536984df23c8b217a0d039fd0` | HISTORICAL_PRESERVED |
| 74_ | 74_2026-11-30_portal_externo_seguridad.sql | 8982 | `a8165fa27bd4eb28249ec13d9aa45997ae82204cf589644686507aecd1c90ac7` | HISTORICAL_PRESERVED |
| 75_ | 75_2026-11-30_empleado_periodos_company_fk.sql | 2340 | `75a9f05ce71ebddba048af25173f72421711d386dbd3ecce05ebf95cae12be6b` | HISTORICAL_PRESERVED |
| 76_ | 76_2026-11-30_cesado_proceso_fecha_envio_macros.sql | 1777 | `bd12712f60b0a4a7fd64b7e08ce7552a6a56ff2332440e425a124fd459c27b40` | HISTORICAL_PRESERVED |
| 77_ | 77_2026-11-30_portal_externo_correo_otp.sql | 1622 | `90ce4d7902e0d29e74672cba318374a543b759cbc1ce3a0902aebfb52853067b` | HISTORICAL_PRESERVED |
| 78_ | 78_2026-12-01_retirar_base_maestra_portal_section.sql | 1807 | `725b110e7ff02da486b6300f14c02bb28145895839a1c522fd0e1f3b2dfef31c` | HISTORICAL_PRESERVED |
| 79_ | 79_2026-12-01_indicadores_politica_mensual.sql | 2362 | `9dec1fb129465b24776e8439d6408fe542591df81f11ef1fc0dd9e8e0f5a270f` | HISTORICAL_PRESERVED |
| 80_ | 80_2026-12-02_motor_conexiones_automatizaciones.sql | 7874 | `e85445c487aa01090b2d92ebd63b5ea9ae09d8e3c037b0f6f9a5a7e984564bb5` | HISTORICAL_PRESERVED |
| 81_ | 81_2026-12-02_clasificacion_procesos_persistida.sql | 5062 | `a709ca1b36574acc373597c10790e53fdbd91ee3c67c122106e579f10c1698d9` | HISTORICAL_PRESERVED |
| 82_ | 82_2026-12-03_empleados_saldos_buk_sync.sql | 1132 | `4e0e87ea72824d47a31452f0a52d57d18447b1a1ef5ff11dd6a760393bb89d28` | HISTORICAL_PRESERVED |
| 83_ | 83_2026-12-03_ledger_v2_persistencia.sql | 11323 | `9609d712948ac4d5a8384631e194608efc6b573f0c7fd36e23a7dc4aa5f463bf` | HISTORICAL_PRESERVED |
| 84_ | 84_2026-12-03_temp_v2_staging.sql | 5592 | `75adbac2f254056127db0084b26b1b3021cc74b4578e71a9fcfcc67170459bcd` | HISTORICAL_PRESERVED |
| 85_ | 85_2026-12-04_apertura_v2_oficial.sql | 5278 | `9955e074f18c2cdeca0fbab64133d7e307ef16a8c88c48178739a8b18b21bc2c` | HISTORICAL_PRESERVED |
| 86_ | 86_2026-12-06_orquestacion_flujos.sql | 12693 | `c8067c17745745e979e2a0b2faea9c1604e601c6fbb3a9454c7e7066e0c1b6d2` | HISTORICAL_PRESERVED |
| 87_ | 87_2026-12-06_ledgerfinal_archivo_depuracion_847.sql | 30801 | `8ce41aa8510270b6b2c8fd0aebeb0532a8191e3876aef61a5e3604479dcd6521` | HISTORICAL_PRESERVED |
| 88_ | 88_2026-12-06_historico_compras_convenios.sql | 10074 | `eb265670b41d2505e5393df1cb381cb530baa7f0fc8fd3d9beb486a9e381b5ff` | HISTORICAL_PRESERVED |
| 89_ | 89_2026-12-07_fraccionamiento_7_8_15.sql | 9948 | `50436efad89ce310568c280b251fb9433e3cfe043bfc209d966f657dd070fb78` | HISTORICAL_PRESERVED |
| 90_ | 90_2026-12-07_precision_decimal_vacacional.sql | 14940 | `38dcb134914ecc83ec4cf78089d510c6c55d17186841c4c078f8c8f4a8ed1098` | HISTORICAL_PRESERVED |
| 91_ | 91_2026-12-07_consolidacion_seguimiento_evidencia.sql | 6763 | `03ac1a32d8439cd183c1df5fa333fae1e4b36ef598d743247beb92946f8ce1c3` | HISTORICAL_PRESERVED |
| 92_ | 92_2026-12-07_endpoint_consolidacion_vacacional.sql | 3062 | `290ba615c92962d9476cdc5524578cd3aa98ad1d1dc35bd58fc1fc0adb8f5eaa` | HISTORICAL_PRESERVED |
| 93_ | 93_2026-12-10_indicadores_ciclo_trimestral.sql | 7447 | `cf5277bdacad9882db3223e1b49199edac237ba52b5353bfdea08f86fe665203` | HISTORICAL_PRESERVED |
| 94_ | 94_2026-12-11_indicadores_job_ciclo.sql | 1012 | `826b333fdc048ad852e18ecfb04b28249ed7dc7899f391e16e3a8d29d797d74a` | HISTORICAL_PRESERVED |
| 95_ | 95_2026-12-12_alertas_calendario_simulador.sql | 4551 | `d6c57ae679a36e5134998097351efb4f45b7448935203c4672e0d3f0725a70ae` | HISTORICAL_PRESERVED |
| 96_ | 96_2026-12-12_indicadores_fotos_objetivos.sql | 6165 | `febb484cbf0026ae55f4a9de4cb8c5782d4447deacf1647f5b38d15bf566110c` | HISTORICAL_PRESERVED |
| 97_ | 97_2026-12-11_endpoint_cache_refresh.sql | 1902 | `95583ed4d071a3b575634b824af8a558538e99b31250d52b48acc47590cc7061` | HISTORICAL_PRESERVED |
| 98_ | 98_2026-12-11_regularizar_atribuciones_erick.sql | 5953 | `26d191e24bb747d5d29dc2561eefb8114a58730c624afa66c7217b7cc4bc938b` | HISTORICAL_PRESERVED |
| 99_ | 99_2026-12-12_indicadores_excepciones_versionado.sql | 10141 | `53bb90d8195d315b7c8826160b81e392ee7ef62bb7f3ffc879af446f4e6cfd46` | HISTORICAL_PRESERVED |

Total de scripts: 
101

Ver tambien: `LEEME.md` (guia historica preservada), `RETIRADOS.md`, `../../baseline/v2.0/README.md`.
