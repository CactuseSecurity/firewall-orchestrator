-- issue #5993: each user keeps their own column layout of the workflow task list views
INSERT INTO config_user_key (config_key) VALUES ('reqTaskListUserColumnLayouts') ON CONFLICT DO NOTHING;
