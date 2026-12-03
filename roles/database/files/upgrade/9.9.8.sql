-- The colour scheme of the navigation bar is replaced by the UI themes (uiTheme and its five colours).
-- Installations with the green, red or purple scheme start with the default theme.
DELETE FROM config WHERE config_key = 'colorScheme';

insert into config (config_key, config_value, config_user) VALUES ('uiTheme', 'fwo', 0) ON CONFLICT DO NOTHING;
insert into config (config_key, config_value, config_user) VALUES ('uiThemeBrand', '#054b8c', 0) ON CONFLICT DO NOTHING;
insert into config (config_key, config_value, config_user) VALUES ('uiThemeNav', '#054b8c', 0) ON CONFLICT DO NOTHING;
insert into config (config_key, config_value, config_user) VALUES ('uiThemeHeading', '#2684be', 0) ON CONFLICT DO NOTHING;
insert into config (config_key, config_value, config_user) VALUES ('uiThemePageBg', '#eef2f6', 0) ON CONFLICT DO NOTHING;
insert into config (config_key, config_value, config_user) VALUES ('uiThemeTableHead', '#e3e9f0', 0) ON CONFLICT DO NOTHING;
-- eye-friendly (tinted) status colours, off by default
insert into config (config_key, config_value, config_user) VALUES ('uiThemeSoftColors', 'False', 0) ON CONFLICT DO NOTHING;
